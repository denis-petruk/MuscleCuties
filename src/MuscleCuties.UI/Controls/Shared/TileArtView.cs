using MuscleCuties.UI.Models.UI.Common;
using MuscleCuties.UI.Resources.Styles;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>Shows a <see cref="TileArt"/> at the view's own size in the active appearance. The native handler draws the
/// layers once, away from the UI thread, and keeps the finished tile, so a list only swaps ready pictures.</summary>
public sealed class TileArtView : View
{
    /// <summary>The picture; null leaves the tile empty.</summary>
    public static readonly BindableProperty ArtProperty = BindableProperty.Create(
        nameof(Art), typeof(TileArt), typeof(TileArtView));

    /// <summary>True when the Day drawings are shown.</summary>
    public static readonly BindableProperty IsDayProperty = BindableProperty.Create(
        nameof(IsDay), typeof(bool), typeof(TileArtView), true);

    private readonly AppThemeSubscription _theme;

    /// <summary>Creates the tile; it is decoration, so the screen reader skips it.</summary>
    public TileArtView()
    {
        InputTransparent = true;
        AutomationProperties.SetIsInAccessibleTree(this, false);
        _theme = new AppThemeSubscription(FollowAppearance);
        FollowAppearance();
        Loaded += (_, _) =>
        {
            FollowAppearance();
            _theme.Attach();
        };
        Unloaded += (_, _) => _theme.Detach();
    }

    /// <summary>The picture to show.</summary>
    public TileArt? Art
    {
        get => (TileArt?)GetValue(ArtProperty);
        set => SetValue(ArtProperty, value);
    }

    /// <summary>True when the Day drawings are shown.</summary>
    public bool IsDay
    {
        get => (bool)GetValue(IsDayProperty);
        private set => SetValue(IsDayProperty, value);
    }

    private void FollowAppearance() => IsDay = !AppThemeResources.IsDark;
}
