namespace MuscleCuties.UI.Services.Nutrition;

/// <summary>Decides when she has finished speaking: a pause after words ends the phrase, silence from the start gives up,
/// and no phrase is longer than the limit.</summary>
public sealed class SpeechEndpoint
{
    /// <summary>The pause that ends a phrase; long enough to think of the next food.</summary>
    public static readonly TimeSpan PauseAfterWords = TimeSpan.FromSeconds(1.8);
    /// <summary>How long to wait for the first word.</summary>
    public static readonly TimeSpan WaitForFirstWord = TimeSpan.FromSeconds(7);
    /// <summary>The longest phrase.</summary>
    public static readonly TimeSpan LongestPhrase = TimeSpan.FromSeconds(25);

    private readonly TimeSpan _startedAt;
    private TimeSpan _lastChangeAt;

    /// <summary>Starts listening at a moment of the caller's clock.</summary>
    public SpeechEndpoint(TimeSpan startedAt) => _startedAt = _lastChangeAt = startedAt;

    /// <summary>The words heard so far.</summary>
    public string Transcript { get; private set; } = string.Empty;

    /// <summary>Takes the recogniser's latest reading; an empty one never erases words already heard.</summary>
    public void Hear(string? transcript, TimeSpan now)
    {
        if (string.IsNullOrWhiteSpace(transcript) || transcript == Transcript) return;
        Transcript = transcript;
        _lastChangeAt = now;
    }

    /// <summary>True when listening should end.</summary>
    public bool IsOver(TimeSpan now) =>
        now - _startedAt >= LongestPhrase ||
        now - _lastChangeAt >= (Transcript.Length > 0 ? PauseAfterWords : WaitForFirstWord);
}
