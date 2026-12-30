using System.Diagnostics;
using System.Globalization;
using AVFoundation;
using Foundation;
using MuscleCuties.UI.Services.Nutrition;
using Speech;
using UIKit;

namespace MuscleCuties.UI.Platforms.iOS;

/// <summary>Turns one spoken phrase into text with Apple's recogniser: on the phone when it knows the language, and through
/// Apple's servers only when the caller says she agreed.</summary>
internal sealed class LocalFoodSearchDictation : IFoodSearchDictation
{
#if DEBUG
    // Simulator QA only: an audio file to read instead of the microphone.
    private const string AudioFileVariable = "MC_DICTATION_AUDIO_FILE";
#endif
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan ResultLimit = TimeSpan.FromSeconds(4);
    // The recogniser's own codes for "there were no words in the sound".
    private static readonly nint[] NoSpeechCodes = [203, 1110];
    private int _active;

    public async Task<FoodSearchDictationResult> ListenAsync(
        bool allowsOnline, CancellationToken finish, CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _active, 1, 0) != 0)
            return new(FoodSearchDictationOutcome.Unavailable);

        using var capture = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var center = NSNotificationCenter.DefaultCenter;
        using var background = center.AddObserver(UIApplication.DidEnterBackgroundNotification, _ => capture.Cancel());
        try
        {
            capture.Token.ThrowIfCancellationRequested();
            if (!await IsSpeechAllowedAsync(capture.Token))
                return new(FoodSearchDictationOutcome.Denied);

            // A region Apple does not list ("en-KZ") makes the recogniser null, so the language picks one it has.
            using var locale = new NSLocale(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru" ? "ru-RU" : "en-US");
            using var recognizer = new SFSpeechRecognizer(locale);
            var onDevice = recognizer.SupportsOnDeviceRecognition;
            if (!onDevice && !allowsOnline)
                return new(FoodSearchDictationOutcome.NeedsOnlineConsent);
            if (!recognizer.Available)
                return new(FoodSearchDictationOutcome.Unavailable);

#if DEBUG
            if (Environment.GetEnvironmentVariable(AudioFileVariable) is { Length: > 0 } path)
            {
                using var file = new SFSpeechUrlRecognitionRequest(NSUrl.FromFilename(path));
                Configure(file, onDevice);
                return await RecognizeAsync(recognizer, file, () => { }, finish, capture.Token);
            }
#endif
            if (!await AVCaptureDevice.RequestAccessForMediaTypeAsync(AVAuthorizationMediaType.Audio).WaitAsync(capture.Token))
                return new(FoodSearchDictationOutcome.Denied);
            capture.Token.ThrowIfCancellationRequested();
            // Waking the microphone can take seconds; away from the main thread the screen says "Listening" at once.
            return await Task.Run(() => ListenToMicrophoneAsync(recognizer, onDevice, finish, capture));
        }
        catch (OperationCanceledException) when (capture.IsCancellationRequested)
        {
            return new(FoodSearchDictationOutcome.Canceled);
        }
        catch (Exception ex)
        {
            // The audio engine reports a busy microphone as a native exception; typing always remains.
            Trace.WriteLine($"[Dictation] Listening failed ({ex.GetType().Name}).");
            return new(FoodSearchDictationOutcome.Unavailable);
        }
        finally
        {
            center.RemoveObserver(background);
            Volatile.Write(ref _active, 0);
        }
    }

    private static async Task<bool> IsSpeechAllowedAsync(CancellationToken cancellationToken)
    {
        var permission = SFSpeechRecognizer.AuthorizationStatus;
        if (permission == SFSpeechRecognizerAuthorizationStatus.NotDetermined)
        {
            var authorization = new TaskCompletionSource<SFSpeechRecognizerAuthorizationStatus>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            SFSpeechRecognizer.RequestAuthorization(status => authorization.TrySetResult(status));
            permission = await authorization.Task.WaitAsync(cancellationToken);
        }

        return permission == SFSpeechRecognizerAuthorizationStatus.Authorized;
    }

    private static void Configure(SFSpeechRecognitionRequest request, bool onDevice)
    {
        request.RequiresOnDeviceRecognition = onDevice;
        request.ShouldReportPartialResults = true;
        request.TaskHint = SFSpeechRecognitionTaskHint.Dictation;
    }

    private static async Task<FoodSearchDictationResult> ListenToMicrophoneAsync(
        SFSpeechRecognizer recognizer, bool onDevice, CancellationToken finish, CancellationTokenSource capture)
    {
        using var request = new SFSpeechAudioBufferRecognitionRequest();
        Configure(request, onDevice);
        using var engine = new AVAudioEngine();
        var session = AVAudioSession.SharedInstance();
        var previousCategory = session.Category;
        var previousMode = session.Mode;
        var previousOptions = session.CategoryOptions;
        using var interruption = NSNotificationCenter.DefaultCenter.AddObserver(
            AVAudioSession.InterruptionNotification, _ => capture.Cancel());
        var categoryChanged = false;
        var active = false;
        AVAudioInputNode? input = null;
        try
        {
            categoryChanged = session.SetCategory(AVAudioSessionCategory.Record) is null;
            active = categoryChanged && session.SetActive(true, out _);
            if (!active)
                return new(FoodSearchDictationOutcome.Unavailable);

            var node = engine.InputNode;
            using var format = node.GetBusOutputFormat(0);
            if (format.ChannelCount == 0 || format.SampleRate <= 0)
                return new(FoodSearchDictationOutcome.Unavailable);

            node.InstallTapOnBus(0, 1024, format, (buffer, _) => request.Append(buffer));
            input = node;
            engine.Prepare();
            if (!engine.StartAndReturnError(out _))
                return new(FoodSearchDictationOutcome.Unavailable);

            return await RecognizeAsync(recognizer, request, () =>
            {
                engine.Stop();
                request.EndAudio();
            }, finish, capture.Token);
        }
        finally
        {
            engine.Stop();
            input?.RemoveTapOnBus(0);
            NSNotificationCenter.DefaultCenter.RemoveObserver(interruption);
            if (active)
                session.SetActive(false, AVAudioSessionSetActiveOptions.NotifyOthersOnDeactivation, out _);
            if (categoryChanged)
                session.SetCategory(previousCategory, previousMode, previousOptions, out _);
        }
    }

    /// <summary>Follows the partial results until the phrase ends, then waits a moment for the final text. Words already
    /// heard are used when the final text does not come.</summary>
    private static async Task<FoodSearchDictationResult> RecognizeAsync(
        SFSpeechRecognizer recognizer, SFSpeechRecognitionRequest request, Action endAudio,
        CancellationToken finish, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        var endpoint = new SpeechEndpoint(clock.Elapsed);
        var gate = new object();
        var ended = new TaskCompletionSource<FoodSearchDictationOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = recognizer.GetRecognitionTask(request, (result, error) =>
        {
            lock (gate)
                endpoint.Hear(result?.BestTranscription.FormattedString, clock.Elapsed);
            if (error is not null)
                ended.TrySetResult(NoSpeechCodes.Contains(error.Code)
                    ? FoodSearchDictationOutcome.NoSpeech
                    : FoodSearchDictationOutcome.Unavailable);
            else if (result?.Final == true)
                ended.TrySetResult(FoodSearchDictationOutcome.NoSpeech);
        });
        try
        {
            while (!ended.Task.IsCompleted && !finish.IsCancellationRequested && !IsOver())
                await Task.Delay(PollInterval, cancellationToken);
            endAudio();
            var outcome = FoodSearchDictationOutcome.NoSpeech;
            try
            {
                outcome = await ended.Task.WaitAsync(ResultLimit, cancellationToken);
            }
            catch (TimeoutException)
            {
                // The partial text below is the answer.
            }

            lock (gate)
                return endpoint.Transcript.Length > 0
                    ? new(FoodSearchDictationOutcome.Recognized, endpoint.Transcript)
                    : new(outcome);
        }
        finally
        {
            task.Cancel();
            task.Dispose();
        }

        bool IsOver()
        {
            lock (gate)
                return endpoint.IsOver(clock.Elapsed);
        }
    }
}
