#if IOS || MACCATALYST
using System.Diagnostics;
using CoreGraphics;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using MuscleCuties.UI.Resources.Styles;
using MuscleCuties.UI.Services.Localization;
using UIKit;

namespace MuscleCuties.UI;

/// <summary>Covers every window with the neutral logo surface while the app is inactive, keeps it covered
/// until the account and safety are revalidated, and falls back to the neutral sign-in surface on failure.</summary>
public static class ApplePrivacyShieldHelper
{
    private const int PrivacyShieldTag = 20491214;
    private const double LogoAspectRatio = 236d / 34d;
    private static readonly TimeSpan RestoreTimeout = TimeSpan.FromSeconds(8);
    private static readonly object RestoreGate = new();
    private static CancellationTokenSource? _restoreCancellation;
    private static long _restoreVersion;
    private static bool _restoreInProgress;

    /// <summary>Covers every window of the scene synchronously, before iOS takes the switcher snapshot.</summary>
    public static void ShowPrivacyShield(UIScene? scene = null)
    {
        CancelRestore();
        var logo = ResolveLogo();
        var background = ResolveNeutralBackground();
        var label = ResolvePrivacyLabel();

        foreach (var window in Windows(scene))
        {
            window.EndEditing(true);
            var shield = window.ViewWithTag(PrivacyShieldTag) as PrivacyShieldView;
            if (shield is null)
            {
                shield = new PrivacyShieldView
                {
                    Frame = window.Bounds,
                    AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight,
                    Tag = PrivacyShieldTag
                };
                UIView.PerformWithoutAnimation(() =>
                {
                    shield.Layer.RemoveAllAnimations();
                    window.AddSubview(shield);
                    window.BringSubviewToFront(shield);
                    shield.SetNeedsLayout();
                    shield.LayoutIfNeeded();
                });
            }

            shield.Apply(logo, background, label);
        }
    }

    /// <summary>Removes the shield from every window of the scene. Safe to call when none is shown.</summary>
    public static void HidePrivacyShield(UIScene? scene = null)
    {
        UIView.PerformWithoutAnimation(() =>
        {
            foreach (var window in Windows(scene))
                window.ViewWithTag(PrivacyShieldTag)?.RemoveFromSuperview();
        });
    }

    /// <summary>Starts the bounded account and safety validation while the neutral shield stays up.</summary>
    public static void RestoreAfterActivation(UIScene? scene = null)
    {
        if (!HasPrivacyShield(scene))
            return;

        long version;
        CancellationTokenSource cancellation;
        lock (RestoreGate)
        {
            if (_restoreInProgress)
                return;

            _restoreInProgress = true;
            version = ++_restoreVersion;
            cancellation = new CancellationTokenSource();
            _restoreCancellation = cancellation;
        }

        MainThread.BeginInvokeOnMainThread(() => _ = RunRestoreAsync(scene, version, cancellation));
    }

    /// <summary>Validates the return on the UI thread and reveals either verified content or neutral sign-in.</summary>
    private static async Task RunRestoreAsync(UIScene? scene, long version, CancellationTokenSource cancellation)
    {
        var completed = false;
        try
        {
            var shell = await MainThread.InvokeOnMainThreadAsync(() => Shell.Current as AppShell);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
            timeout.CancelAfter(RestoreTimeout);

            var ready = shell is not null &&
                await shell.ValidateProtectedReturnAsync(timeout.Token);
            if (ready && !timeout.IsCancellationRequested && IsCurrentRestore(version))
            {
                CompleteRestore(scene, version);
                completed = true;
                return;
            }

            if (shell is not null && IsCurrentRestore(version))
            {
                var recovered = await shell.ShowProtectedReturnRecoveryAsync();
                if (recovered && IsCurrentRestore(version))
                {
                    CompleteRestore(scene, version);
                    completed = true;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[PrivacyShield] Protected return failed ({exception.GetType().Name}).");
        }
        finally
        {
            if (!completed)
                ReleaseFailedRestore(version, cancellation);
        }
    }

    /// <summary>Marks this restore current when its version and cancellation have not been replaced.</summary>
    private static bool IsCurrentRestore(long version)
    {
        lock (RestoreGate)
            return version == _restoreVersion && _restoreInProgress;
    }

    /// <summary>Publishes the verified or neutral surface by removing this scene's cover.</summary>
    private static void CompleteRestore(UIScene? scene, long version)
    {
        lock (RestoreGate)
        {
            if (version != _restoreVersion || !_restoreInProgress)
                return;

            _restoreInProgress = false;
            var cancellation = _restoreCancellation;
            _restoreCancellation = null;
            cancellation?.Dispose();
        }

        HidePrivacyShield(scene);
    }

    /// <summary>Clears a failed validation without hiding the neutral cover or replacing a newer restore.</summary>
    private static void ReleaseFailedRestore(long version, CancellationTokenSource cancellation)
    {
        lock (RestoreGate)
        {
            if (version != _restoreVersion || !ReferenceEquals(_restoreCancellation, cancellation))
                return;
            _restoreInProgress = false;
            _restoreCancellation = null;
        }

        cancellation.Dispose();
    }

    /// <summary>Invalidates pending restores and cancels their validation when the app becomes inactive again.</summary>
    private static void CancelRestore()
    {
        lock (RestoreGate)
        {
            _restoreVersion++;
            _restoreInProgress = false;
            var cancellation = _restoreCancellation;
            _restoreCancellation = null;
            cancellation?.Cancel();
            cancellation?.Dispose();
        }
    }

    /// <summary>True when any window in the scene still carries the shield.</summary>
    private static bool HasPrivacyShield(UIScene? scene)
    {
        foreach (var window in Windows(scene))
        {
            if (window.ViewWithTag(PrivacyShieldTag) is not null)
                return true;
        }

        return false;
    }

    /// <summary>The scene's windows, or every connected window scene's windows when no scene is given.</summary>
    private static IEnumerable<UIWindow> Windows(UIScene? scene)
    {
        if (scene is UIWindowScene windowScene)
            return windowScene.Windows;

        return UIApplication.SharedApplication.ConnectedScenes
            .OfType<UIWindowScene>()
            .SelectMany(connectedScene => connectedScene.Windows);
    }

    /// <summary>Loads the brand wordmark that matches the current appearance.</summary>
    private static UIImage? ResolveLogo()
    {
        var name = AppThemeResources.IsDark
            ? "brand_wordmark_dusk"
            : "brand_wordmark_day";
        return UIImage.FromBundle(name + ".png")
            ?? UIImage.FromBundle(name)
            ?? UIImage.FromFile(name + ".png");
    }

    /// <summary>Resolves the opaque neutral Day or Dusk canvas, independent of the cycle phase.</summary>
    private static UIColor ResolveNeutralBackground()
    {
        var appearance = AppThemeResources.IsDark ? AdaptiveAppearance.Dusk : AdaptiveAppearance.Day;
        var tokens = AppThemeResources.GetAdaptiveTokens(AdaptivePhaseState.Neutral, appearance);
        return ToUIColor(tokens.Canvas);
    }

    /// <summary>A localized purpose for the single accessible modal cover element.</summary>
    private static string ResolvePrivacyLabel() =>
        $"{UiTextCatalog.Get("Dashboard_Startup_LogoA11y")}. {UiTextCatalog.Get("Profile_Privacy_Title")}";

    /// <summary>Converts a theme colour to UIKit without changing its opacity.</summary>
    private static UIColor ToUIColor(Color color) =>
        UIColor.FromRGBA(
            (nfloat)color.Red,
            (nfloat)color.Green,
            (nfloat)color.Blue,
            (nfloat)color.Alpha);

    /// <summary>The opaque neutral cover with the logo at its native aspect ratio and modal accessibility.</summary>
    private sealed class PrivacyShieldView : UIView
    {
        private readonly UIImageView _logo = new()
        {
            ContentMode = UIViewContentMode.ScaleAspectFit,
            UserInteractionEnabled = false,
            AccessibilityElementsHidden = true,
            IsAccessibilityElement = false
        };

        public PrivacyShieldView()
        {
            Opaque = true;
            UserInteractionEnabled = true;
            AccessibilityViewIsModal = true;
            IsAccessibilityElement = true;
            AccessibilityTraits = UIAccessibilityTrait.StaticText;
            AddSubview(_logo);
        }

        public void Apply(UIImage? logo, UIColor background, string label)
        {
            BackgroundColor = background;
            Opaque = true;
            _logo.Image = logo;
            AccessibilityLabel = label;
            SetNeedsLayout();
            LayoutIfNeeded();
        }

        public override void LayoutSubviews()
        {
            base.LayoutSubviews();
            var width = Math.Min(Bounds.Width * 0.6, 236d);
            var height = width / LogoAspectRatio;
            if (height > Bounds.Height * 0.5)
            {
                height = Bounds.Height * 0.5;
                width = height * LogoAspectRatio;
            }

            _logo.Frame = new CGRect(
                (Bounds.Width - width) / 2d,
                (Bounds.Height - height) / 2d,
                width,
                height);
        }
    }
}
#endif
