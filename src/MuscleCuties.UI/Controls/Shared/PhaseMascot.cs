using MuscleCuties.UI.Models.UI.Cycle;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>Shared 112 pt companion from the reviewed Bloom kit. The whole illustration follows the
/// resolved adaptive key and returns to neutral art while the context is private or unresolved.</summary>
public sealed class PhaseMascot : Grid
{
    public static readonly BindableProperty PoseProperty = BindableProperty.Create(
        nameof(Pose), typeof(KittenArtPose), typeof(PhaseMascot), KittenArtPose.Comfort,
        propertyChanged: static (bindable, _, pose) => ((PhaseMascot)bindable)._art.Pose = (KittenArtPose)pose);

    private readonly AdaptiveKittenArt _art;

    public PhaseMascot()
    {
        WidthRequest = 112;
        HeightRequest = 112;
        InputTransparent = true;
        AutomationProperties.SetIsInAccessibleTree(this, false);
        _art = new AdaptiveKittenArt { Pose = KittenArtPose.Comfort };
        Children.Add(_art);
    }

    public KittenArtPose Pose
    {
        get => (KittenArtPose)GetValue(PoseProperty);
        set => SetValue(PoseProperty, value);
    }
}
