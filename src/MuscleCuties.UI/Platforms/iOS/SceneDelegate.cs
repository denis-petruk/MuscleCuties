using System.Diagnostics.CodeAnalysis;
using Foundation;
using UIKit;

namespace MuscleCuties.UI;

[Register("SceneDelegate")]
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix",
    Justification = "Standard iOS SceneDelegate class name.")]
/// <summary>Per-scene lifecycle for the neutral privacy shield. The cover is installed synchronously on
/// resign and stays until the protected return has been validated.</summary>
public sealed class SceneDelegate : MauiUISceneDelegate
{
    [Export("sceneWillResignActive:")]
    [SuppressMessage("Performance", "CA1822:Mark members as static",
        Justification = "iOS ObjC selector export requires instance member.")]
    /// <summary>Covers this scene as soon as it stops being front most, before the switcher snapshot is taken.</summary>
    public void WillResignActive(UIScene scene)
    {
        ApplePrivacyShieldHelper.ShowPrivacyShield(scene);
    }

    /// <summary>Tells the app the scene entered the background and keeps the cover installed.</summary>
    public override void DidEnterBackground(UIScene scene)
    {
        ApplePrivacyShieldHelper.ShowPrivacyShield(scene);
        base.DidEnterBackground(scene);
    }

    [Export("sceneDidBecomeActive:")]
    [SuppressMessage("Performance", "CA1822:Mark members as static",
        Justification = "iOS ObjC selector export requires instance member.")]
    /// <summary>Starts protected validation; the shield is removed only after verified content or neutral sign-in is ready.</summary>
    public void DidBecomeActive(UIScene scene)
    {
        ApplePrivacyShieldHelper.RestoreAfterActivation(scene);
    }
}
