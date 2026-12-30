using System.Diagnostics.CodeAnalysis;
using Foundation;
using UIKit;

namespace MuscleCuties.UI;

[Register("AppDelegate")]
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix",
    Justification = "Standard iOS AppDelegate class name.")]
/// <summary>iOS application entry point: builds the MAUI app, covers the screen while the app is not front
/// most, coordinates protected restoration, and forwards <c>musclecuties://</c> links to Shell.</summary>
public class AppDelegate : MauiUIApplicationDelegate
{
    /// <summary>Creates the app the platform runs.</summary>
    protected override MauiApp CreateMauiApp()
    {
        return MauiProgram.CreateMauiApp();
    }

    /// <summary>Tells the app it is leaving the foreground and covers before the system takes a snapshot.</summary>
    public override void OnResignActivation(UIApplication application)
    {
        ApplePrivacyShieldHelper.ShowPrivacyShield();
        base.OnResignActivation(application);
    }

    /// <summary>Tells the app it entered the background and keeps the neutral cover installed.</summary>
    public override void DidEnterBackground(UIApplication application)
    {
        ApplePrivacyShieldHelper.ShowPrivacyShield();
        base.DidEnterBackground(application);
    }

    /// <summary>Tells the app it is active again and starts the bounded protected validation.</summary>
    public override void OnActivated(UIApplication application)
    {
        ApplePrivacyShieldHelper.RestoreAfterActivation();
        base.OnActivated(application);
    }

    /// <summary>Handles a URL the system opened.</summary>
    public override bool OpenUrl(UIApplication application, NSUrl url, NSDictionary options)
    {
        if (url is not null && url.Scheme == "musclecuties")
        {
            var host = url.Host;
            if (!string.IsNullOrEmpty(host) && Shell.Current is { } shell)
            {
                MainThread.BeginInvokeOnMainThread(async () =>
                {
                    try
                    {
                        await shell.GoToAsync(host);
                    }
                    catch
                    {
                        // Ignore unrecognized deep link route
                    }
                });
                return true;
            }
        }

        return url is not null && base.OpenUrl(application, url, options);
    }
}
