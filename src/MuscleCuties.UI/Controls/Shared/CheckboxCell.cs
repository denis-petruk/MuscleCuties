#if IOS
using UIKit;
#endif
using Microsoft.Maui.Controls.Shapes;
using Path = Microsoft.Maui.Controls.Shapes.Path;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>
/// The one checkbox in the app. It is a square with a tick, drawn from the same theme roles as
/// <c>SelectionCheckbox</c>, because the platform checkbox arrives as a circle and read as a radio
/// ring wherever it sat beside real radios. Height stays at the minimum touch size so the control
/// keeps a full tap target while the box itself stays 28 pt.
/// </summary>
public sealed class CheckboxCell : ContentView
{
    public static readonly BindableProperty IsCheckedProperty = BindableProperty.Create(
        nameof(IsChecked),
        typeof(bool),
        typeof(CheckboxCell),
        false,
        BindingMode.TwoWay,
        propertyChanged: static (bindable, _, _) => ((CheckboxCell)bindable).ApplyState());

    /// <summary>Whether a tap on the box toggles it. Rows that own a toggle command turn this off,
    /// so the tap reaches the row instead of toggling twice.</summary>
    public static readonly BindableProperty TogglesOnTapProperty = BindableProperty.Create(
        nameof(TogglesOnTap),
        typeof(bool),
        typeof(CheckboxCell),
        true,
        propertyChanged: static (bindable, _, newValue) => ((CheckboxCell)bindable).ApplyTapHandler((bool)newValue));

    private const string TickPath = "M5 12L10 17L19 7";

    private readonly Border _box;
    private readonly Path _tick;
    private readonly TapGestureRecognizer _tap;

    /// <summary>Builds the box, which is the only visual the caller places.</summary>
    public CheckboxCell()
    {
        _tick = new Path
        {
            Data = new PathGeometryConverter().ConvertFromInvariantString(TickPath) as Geometry,
            Stroke = Colors.White,
            StrokeThickness = 2,
            StrokeLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            WidthRequest = 14,
            HeightRequest = 14,
            Aspect = Stretch.Uniform,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            InputTransparent = true
        };

        _box = new Border
        {
            WidthRequest = 28,
            HeightRequest = 28,
            StrokeThickness = 1.5,
            StrokeShape = new RoundRectangle { CornerRadius = 8 },
            Padding = 0,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            InputTransparent = true,
            Content = _tick
        };

        WidthRequest = 28;
        HeightRequest = 44;

        var frame = new Grid
        {
            Children = { _box },
            InputTransparent = true
        };
        Content = frame;

        _tap = new TapGestureRecognizer();
        _tap.Tapped += OnTapped;
        GestureRecognizers.Add(_tap);

        PropertyChanged += OnControlPropertyChanged;
        ApplyState();
    }

    /// <summary>The checked state, written through to the caller's two-way binding.</summary>
    public bool IsChecked
    {
        get => (bool)GetValue(IsCheckedProperty);
        set => SetValue(IsCheckedProperty, value);
    }

    /// <summary>Whether a tap on the box toggles it.</summary>
    public bool TogglesOnTap
    {
        get => (bool)GetValue(TogglesOnTapProperty);
        set => SetValue(TogglesOnTapProperty, value);
    }

    /// <summary>Paints the box, the tick and the spoken state from the current checked value.</summary>
    private void ApplyState()
    {
        var checkedNow = IsChecked;

        _box.BackgroundColor = checkedNow
            ? ThemeColor("PrimaryDark")
            : Colors.Transparent;
        _box.Stroke = checkedNow
            ? ThemeColor("PrimaryDark")
            : ThemeColor("BorderNeutralLight");

        // Dark keeps the same role pair the answer rows use: a pink fill with the white tick.
        if (checkedNow && IsDarkTheme())
        {
            _box.BackgroundColor = ThemeColor("Primary");
            _box.Stroke = ThemeColor("Primary");
        }

        // The tick follows the fill, the same pairing the shared checkmark uses: white on the deep
        // plum of light, dark ink on the light pink of dark.
        _tick.Stroke = IsDarkTheme() ? ThemeColor("TextOnAccentDark") : Colors.White;
        _tick.IsVisible = checkedNow;
        ApplyAccessibilityTraits(checkedNow);
    }

    /// <summary>Re-applies the paint when the appearance changes while the box is on screen.</summary>
    private void OnThemeChanged(object? sender, AppThemeChangedEventArgs e) => ApplyState();

    /// <summary>Adds or removes the tap handler.</summary>
    private void ApplyTapHandler(bool enabled)
    {
        _tap.Tapped -= OnTapped;
        if (enabled)
            _tap.Tapped += OnTapped;
    }

    /// <summary>Flips the box from its own tap.</summary>
    private void OnTapped(object? sender, TappedEventArgs e)
    {
        if (!IsEnabled)
            return;

        IsChecked = !IsChecked;
    }

    /// <summary>Dims a disabled box the way the platform control does.</summary>
    private void OnControlPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IsEnabled))
            Opacity = IsEnabled ? 1 : 0.55;
    }

    /// <summary>Attaches the theme subscription and the spoken state once the view has a handler.</summary>
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();

        if (Application.Current is { } app)
        {
            app.RequestedThemeChanged -= OnThemeChanged;
            app.RequestedThemeChanged += OnThemeChanged;
        }

        ApplyState();
    }

    /// <summary>Carries the checked state in the platform trait, so VoiceOver does not read a bare label.</summary>
    private void ApplyAccessibilityTraits(bool checkedNow)
    {
#if IOS
        if (Handler?.PlatformView is not UIView nativeView)
            return;

        nativeView.IsAccessibilityElement = true;
        var traits = nativeView.AccessibilityTraits | UIAccessibilityTrait.Button;
        traits = checkedNow
            ? traits | UIAccessibilityTrait.Selected
            : traits & ~UIAccessibilityTrait.Selected;
        nativeView.AccessibilityTraits = traits;
#endif
    }

    /// <summary>True while the app is in its dark appearance.</summary>
    private static bool IsDarkTheme() =>
        Application.Current?.RequestedTheme == AppTheme.Dark;

    /// <summary>Reads a colour role from the shared palette.</summary>
    private static Color ThemeColor(string key) =>
        Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Color color
            ? color
            : Colors.Transparent;
}
