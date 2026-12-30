using MuscleCuties.UI.Models.UI.Cycle;
using MuscleCuties.UI.Resources.Styles;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>Shared companion artwork whose approved illustration follows the resolved adaptive
/// asset key. It swaps the whole image instead of tinting the fur, and falls back to the neutral
/// illustration while the context is hidden, unknown or unresolved.</summary>
public sealed class AdaptiveKittenArt : Grid
{
    public static readonly BindableProperty PoseProperty = BindableProperty.Create(
        nameof(Pose),
        typeof(KittenArtPose),
        typeof(AdaptiveKittenArt),
        KittenArtPose.Calendar,
        propertyChanged: static (bindable, _, _) => ((AdaptiveKittenArt)bindable).UpdateSource());

    public static readonly BindableProperty AssetKeyProperty = BindableProperty.Create(
        nameof(AssetKey),
        typeof(string),
        typeof(AdaptiveKittenArt),
        CyclePhaseAssets.NeutralAssetKey,
        propertyChanged: static (bindable, _, _) => ((AdaptiveKittenArt)bindable).UpdateSource());

    private readonly Image _image;
    private readonly AdaptiveKittenArtState _state = new();
    private string? _currentFile;
    private bool _isSubscribed;

    public AdaptiveKittenArt()
    {
        InputTransparent = true;
        AutomationProperties.SetIsInAccessibleTree(this, false);

        _image = new Image
        {
            Aspect = Aspect.AspectFit,
            InputTransparent = true,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill
        };
        AutomationProperties.SetIsInAccessibleTree(_image, false);
        Children.Add(_image);

        this.SetDynamicResource(AssetKeyProperty, "AdaptiveAssetKey");
        UpdateSource();
    }

    public KittenArtPose Pose
    {
        get => (KittenArtPose)GetValue(PoseProperty);
        set => SetValue(PoseProperty, value);
    }

    public string AssetKey
    {
        get => (string)GetValue(AssetKeyProperty);
        set => SetValue(AssetKeyProperty, value);
    }

    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        if (Handler is not null)
            Subscribe();
        else
            Unsubscribe();

        UpdateSource();
    }

    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        if (args.NewHandler is null)
            Unsubscribe();

        base.OnHandlerChanging(args);
    }

    private void Subscribe()
    {
        if (_isSubscribed)
            return;

        AppThemeResources.AdaptiveThemeChanged += OnAdaptiveThemeChanged;
        _isSubscribed = true;
    }

    private void Unsubscribe()
    {
        if (!_isSubscribed)
            return;

        AppThemeResources.AdaptiveThemeChanged -= OnAdaptiveThemeChanged;
        _isSubscribed = false;
    }

    private void OnAdaptiveThemeChanged(object? sender, EventArgs e) =>
        UpdateSource(AppThemeResources.CurrentTokens.AssetKey);

    private void UpdateSource(string? resolvedAssetKey = null)
    {
        if (_image is null)
            return;

        var file = _state.Update(Pose, resolvedAssetKey ?? AssetKey);
        if (string.Equals(file, _currentFile, StringComparison.Ordinal))
            return;

        _currentFile = file;
        _image.Source = ImageSource.FromFile(file);
    }
}
