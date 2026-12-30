using AVFoundation;
using CoreGraphics;
using MuscleCuties.UI.Services.Localization;
using UIKit;

namespace MuscleCuties.UI.Platforms.iOS;

/// <summary>The full-screen camera for one barcode: the live picture, a frame to aim with, close, light, and a way to type.</summary>
internal sealed class BarcodeCameraController : UIViewController
{
    private const float FrameWidthShare = 0.8f;
    private const float FrameHeight = 170;
    private const float FrameCorner = 24;
    private const float FrameStroke = 3;
    private const float Margin = 24;
    private const float RoundButton = 48;
    private const float LinkHeight = 50;
    private const float ButtonShade = 0.45f;

    private readonly AVCaptureDevice _device;
    private readonly Action _close;
    private readonly Action _typeDigits;
    private readonly AVCaptureVideoPreviewLayer _preview;
    private readonly UIView _frame = new();
    private readonly UILabel _hint = new();
    private readonly UIButton _closeButton = new(UIButtonType.System);
    private readonly UIButton _light = new(UIButtonType.System);
    private readonly UIButton _digits = new(UIButtonType.System);

    /// <summary>Creates the camera screen for a configured session.</summary>
    public BarcodeCameraController(AVCaptureSession session, AVCaptureDevice device, Action close, Action typeDigits)
    {
        (_device, _close, _typeDigits) = (device, close, typeDigits);
        _preview = new AVCaptureVideoPreviewLayer(session) { VideoGravity = AVLayerVideoGravity.ResizeAspectFill };
        ModalPresentationStyle = UIModalPresentationStyle.FullScreen;
    }

    /// <summary>White status bar text over the camera picture.</summary>
    public override UIStatusBarStyle PreferredStatusBarStyle() => UIStatusBarStyle.LightContent;

    /// <summary>Builds the screen.</summary>
    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View!.BackgroundColor = UIColor.Black;
        View.Layer.AddSublayer(_preview);

        _frame.Layer.BorderColor = UIColor.White.CGColor;
        _frame.Layer.BorderWidth = FrameStroke;
        _frame.Layer.CornerRadius = FrameCorner;
        _frame.UserInteractionEnabled = false;

        _hint.Text = UiTextCatalog.Get("Nutrition_Barcode_CameraHint");
        _hint.TextColor = UIColor.White;
        _hint.TextAlignment = UITextAlignment.Center;
        _hint.Lines = 0;
        _hint.Font = UIFont.GetPreferredFontForTextStyle(UIFontTextStyle.Headline);

        SetUpRound(_closeButton, "xmark", "Nutrition_Barcode_CloseCamera");
        _closeButton.TouchUpInside += (_, _) => _close();
        SetUpRound(_light, "flashlight.off.fill", "Nutrition_Barcode_Torch");
        _light.Hidden = !_device.HasTorch;
        _light.TouchUpInside += (_, _) => SwitchLight();

        _digits.SetTitle(UiTextCatalog.Get("Nutrition_Barcode_TypeDigits"), UIControlState.Normal);
        _digits.SetTitleColor(UIColor.White, UIControlState.Normal);
        _digits.TitleLabel!.Font = UIFont.GetPreferredFontForTextStyle(UIFontTextStyle.Body);
        _digits.TouchUpInside += (_, _) => _typeDigits();
        View.AddSubviews(_frame, _hint, _closeButton, _light, _digits);
    }

    /// <summary>Lays the picture and the controls out for the current size.</summary>
    public override void ViewDidLayoutSubviews()
    {
        base.ViewDidLayoutSubviews();
        var bounds = View!.Bounds;
        var safe = View.SafeAreaInsets;
        _preview.Frame = bounds;
        var width = bounds.Width * FrameWidthShare;
        _frame.Frame = new CGRect((bounds.Width - width) / 2, (bounds.Height - FrameHeight) / 2, width, FrameHeight);
        var hint = _hint.SizeThatFits(new CGSize(bounds.Width - 2 * Margin, nfloat.MaxValue));
        _hint.Frame = new CGRect(Margin, _frame.Frame.Top - Margin - hint.Height, bounds.Width - 2 * Margin, hint.Height);
        var top = safe.Top + Margin / 2;
        _light.Frame = new CGRect(Margin, top, RoundButton, RoundButton);
        _closeButton.Frame = new CGRect(bounds.Width - Margin - RoundButton, top, RoundButton, RoundButton);
        _digits.Frame = new CGRect(Margin, bounds.Height - safe.Bottom - LinkHeight - Margin, bounds.Width - 2 * Margin, LinkHeight);
    }

    private static void SetUpRound(UIButton button, string symbol, string textKey)
    {
        button.SetImage(UIImage.GetSystemImage(symbol), UIControlState.Normal);
        button.TintColor = UIColor.White;
        button.BackgroundColor = UIColor.Black.ColorWithAlpha(ButtonShade);
        button.Layer.CornerRadius = RoundButton / 2;
        button.AccessibilityLabel = UiTextCatalog.Get(textKey);
    }

    /// <summary>Turns the light on or off. A light that is busy or too hot stays as it is.</summary>
    private void SwitchLight()
    {
        if (!_device.HasTorch || !_device.TorchAvailable || !_device.LockForConfiguration(out _)) return;
        var on = _device.TorchMode != AVCaptureTorchMode.On;
        _device.TorchMode = on ? AVCaptureTorchMode.On : AVCaptureTorchMode.Off;
        _device.UnlockForConfiguration();
        _light.SetImage(UIImage.GetSystemImage(on ? "flashlight.on.fill" : "flashlight.off.fill"), UIControlState.Normal);
        _light.AccessibilityTraits = on ? UIAccessibilityTrait.Button | UIAccessibilityTrait.Selected : UIAccessibilityTrait.Button;
    }

    /// <summary>Releases the camera picture with the screen.</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _preview.Session = null;
            _preview.Dispose();
        }

        base.Dispose(disposing);
    }
}
