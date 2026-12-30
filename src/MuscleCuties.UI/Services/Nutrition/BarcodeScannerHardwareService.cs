#if IOS
using AVFoundation;
using CoreFoundation;
using Foundation;
#endif

namespace MuscleCuties.UI.Services.Nutrition;

/// <summary>Camera capture of barcodes. Only one capture may be live at a time, so starting a new one cancels</summary>
/// the previous session.</summary>
public sealed class BarcodeScannerHardwareService : IBarcodeScannerHardwareService
{
    private readonly object _captureGate = new();
    private CancellationTokenSource? _activeCaptureCts;

    /// <summary>Whether the device has a camera. Asking needs no permission and shows no prompt.</summary>
    public bool HasCamera =>
#if IOS
        AVCaptureDevice.GetDefaultDevice(AVMediaTypes.Video) is not null;
#else
        false;
#endif

    /// <summary>Whether camera access was already granted, without prompting.</summary>
    public async Task<bool> HasCameraPermissionAsync()
    {
        try
        {
            var status = await Permissions.CheckStatusAsync<Permissions.Camera>().ConfigureAwait(false);
            return status == PermissionStatus.Granted;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Asks for camera access on the main thread and reports whether it was granted.</summary>
    public async Task<bool> RequestCameraPermissionAsync()
    {
        try
        {
            var status = await MainThread.InvokeOnMainThreadAsync(Permissions.RequestAsync<Permissions.Camera>).ConfigureAwait(false);
            return status == PermissionStatus.Granted;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Ends whatever capture is running and clears it, so a later start cannot be cancelled by it.</summary>
    public void CancelActiveCapture()
    {
        lock (_captureGate)
        {
            _activeCaptureCts?.Cancel();
            _activeCaptureCts = null;
        }
    }

    /// <summary>Opens the camera for a single code and closes it again. The caller's token and the service's own</summary>
    /// cancellation are linked, so either can end the session.</summary>
    public async Task<BarcodeCameraCaptureResult> CaptureBarcodeAsync(CancellationToken cancellationToken = default)
    {
        CancelActiveCapture();
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_captureGate)
        {
            _activeCaptureCts = linkedCts;
        }

        try
        {
            var granted = await HasCameraPermissionAsync().ConfigureAwait(false)
                          || await RequestCameraPermissionAsync().ConfigureAwait(false);
            if (!granted)
                return new BarcodeCameraCaptureResult(BarcodeCaptureOutcome.PermissionDenied);

            linkedCts.Token.ThrowIfCancellationRequested();
#if IOS
            return await CaptureOnIosCameraAsync(linkedCts.Token).ConfigureAwait(false);
#else
            return new BarcodeCameraCaptureResult(BarcodeCaptureOutcome.CameraUnavailable);
#endif
        }
        catch (OperationCanceledException)
        {
            return new BarcodeCameraCaptureResult(BarcodeCaptureOutcome.Cancelled);
        }
        catch (Exception ex)
        {
            return new BarcodeCameraCaptureResult(BarcodeCaptureOutcome.CameraUnavailable, ErrorMessage: ex.Message);
        }
        finally
        {
            lock (_captureGate)
            {
                if (ReferenceEquals(_activeCaptureCts, linkedCts))
                    _activeCaptureCts = null;
            }
        }
    }

#if IOS
    /// <summary>The iOS capture: a preview session that completes on the first metadata object and always stops the</summary>
    /// session, including when the caller cancels.</summary>
    private static async Task<BarcodeCameraCaptureResult> CaptureOnIosCameraAsync(CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource<BarcodeCameraCaptureResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var session = new AVCaptureSession();
        var device = AVCaptureDevice.GetDefaultDevice(AVMediaTypes.Video);
        if (device is null)
            return new BarcodeCameraCaptureResult(BarcodeCaptureOutcome.CameraUnavailable);

        var input = AVCaptureDeviceInput.FromDevice(device, out var error);
        if (input is null || error is not null || !session.CanAddInput(input))
            return new BarcodeCameraCaptureResult(BarcodeCaptureOutcome.CameraUnavailable);

        session.AddInput(input);
        using var metadataOutput = new AVCaptureMetadataOutput();
        if (!session.CanAddOutput(metadataOutput))
            return new BarcodeCameraCaptureResult(BarcodeCaptureOutcome.CameraUnavailable);

        session.AddOutput(metadataOutput);
        using var queue = new DispatchQueue("com.musclecuties.barcodescanner");
        using var metadataDelegate = new OneShotMetadataDelegate(tcs);
        metadataOutput.SetDelegate(metadataDelegate, queue);

        var supported = metadataOutput.AvailableMetadataObjectTypes;
        var desired = AVMetadataObjectType.EAN13Code
                      | AVMetadataObjectType.EAN8Code
                      | AVMetadataObjectType.UPCECode
                      | AVMetadataObjectType.Code128Code;
        var activeTypes = supported & desired;
        if (activeTypes == 0)
            return new BarcodeCameraCaptureResult(BarcodeCaptureOutcome.UnsupportedSymbology);

        metadataOutput.MetadataObjectTypes = activeTypes;
        using var registration = cancellationToken.Register(() =>
            tcs.TrySetResult(new BarcodeCameraCaptureResult(BarcodeCaptureOutcome.Cancelled)));

        // She sees what the camera sees; without the picture nobody can aim at a barcode.
        var screen = await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var presenter = Platform.GetCurrentUIViewController();
            if (presenter is null)
                return null;
            var controller = new Platforms.iOS.BarcodeCameraController(session, device,
                () => tcs.TrySetResult(new BarcodeCameraCaptureResult(BarcodeCaptureOutcome.Cancelled)),
                () => tcs.TrySetResult(new BarcodeCameraCaptureResult(BarcodeCaptureOutcome.TypeDigits)));
            await presenter.PresentViewControllerAsync(controller, true);
            return controller;
        }).ConfigureAwait(false);
        if (screen is null)
            return new BarcodeCameraCaptureResult(BarcodeCaptureOutcome.CameraUnavailable);

        try
        {
            // Starting blocks its thread for a moment, so it stays off the main one.
            await Task.Run(session.StartRunning, CancellationToken.None).ConfigureAwait(false);
            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            await Task.Run(session.StopRunning, CancellationToken.None).ConfigureAwait(false);
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                await screen.DismissViewControllerAsync(true);
                screen.Dispose();
            }).ConfigureAwait(false);
        }
    }

    /// <summary>Completes the capture exactly once and ignores the further frames the camera keeps delivering.</summary>
    private sealed class OneShotMetadataDelegate(
        TaskCompletionSource<BarcodeCameraCaptureResult> completion) : AVCaptureMetadataOutputObjectsDelegate
    {
        private int _completed;

        /// <summary>Reads the first barcode the camera captured.</summary>
        public override void DidOutputMetadataObjects(
            AVCaptureMetadataOutput captureOutput,
            AVMetadataObject[] metadataObjects,
            AVCaptureConnection connection)
        {
            if (metadataObjects is null || metadataObjects.Length == 0)
                return;

            foreach (var obj in metadataObjects)
            {
                if (obj is not AVMetadataMachineReadableCodeObject readable ||
                    string.IsNullOrWhiteSpace(readable.StringValue))
                    continue;

                if (Interlocked.Exchange(ref _completed, 1) != 0)
                    return;

                var symbology = readable.Type switch
                {
                    AVMetadataObjectType.EAN13Code => BarcodeSymbology.Ean13,
                    AVMetadataObjectType.EAN8Code => BarcodeSymbology.Ean8,
                    AVMetadataObjectType.UPCECode => BarcodeSymbology.UpcE,
                    AVMetadataObjectType.Code128Code => BarcodeSymbology.Code128,
                    _ => BarcodeSymbology.Auto
                };

                completion.TrySetResult(new BarcodeCameraCaptureResult(
                    BarcodeCaptureOutcome.Decoded,
                    readable.StringValue.Trim(),
                    symbology));
                return;
            }
        }
    }
#endif
}
