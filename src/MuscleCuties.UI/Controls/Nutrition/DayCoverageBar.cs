using Microsoft.Maui.Controls.Shapes;

namespace MuscleCuties.UI.Controls.Nutrition;

/// <summary>A thin bar in two parts of the same height: eaten in the action colour, still planned in a pale tone of it.</summary>
public sealed class DayCoverageBar : Border
{
    private const double Thickness = 8d;
    private const double PlannedOpacity = 0.45d;

    /// <summary>Bindable property for <see cref="Eaten"/>.</summary>
    public static readonly BindableProperty EatenProperty = BindableProperty.Create(nameof(Eaten), typeof(float), typeof(DayCoverageBar),
        0f, propertyChanged: static (bindable, _, _) => ((DayCoverageBar)bindable).Divide());
    /// <summary>Bindable property for <see cref="Planned"/>.</summary>
    public static readonly BindableProperty PlannedProperty = BindableProperty.Create(nameof(Planned), typeof(float), typeof(DayCoverageBar),
        0f, propertyChanged: static (bindable, _, _) => ((DayCoverageBar)bindable).Divide());

    private readonly Grid _parts = new() { ColumnSpacing = 0d };

    /// <summary>Builds the track and its two parts.</summary>
    public DayCoverageBar()
    {
        HeightRequest = Thickness;
        StrokeThickness = 0d;
        Padding = 0;
        StrokeShape = new RoundRectangle { CornerRadius = Thickness / 2d };
        SetDynamicResource(BackgroundColorProperty, "AdaptiveHairline");
        _parts.Add(Part(1d), 0);
        _parts.Add(Part(PlannedOpacity), 1);
        Content = _parts;
        Divide();
        AutomationProperties.SetIsInAccessibleTree(this, false);
    }

    /// <summary>The eaten share, 0 to 1.</summary>
    public float Eaten
    {
        get => (float)GetValue(EatenProperty);
        set => SetValue(EatenProperty, value);
    }

    /// <summary>The planned share after the eaten one, 0 to 1.</summary>
    public float Planned
    {
        get => (float)GetValue(PlannedProperty);
        set => SetValue(PlannedProperty, value);
    }

    private static BoxView Part(double opacity)
    {
        // The app's BoxView style draws one-point rules; a part of the bar fills it.
        var part = new BoxView { Opacity = opacity, HeightRequest = -1d, VerticalOptions = LayoutOptions.Fill };
        part.SetDynamicResource(BackgroundColorProperty, "AdaptiveAction");
        part.SetDynamicResource(BoxView.ColorProperty, "AdaptiveAction");
        return part;
    }

    private void Divide()
    {
        var rest = Math.Max(0d, 1d - Eaten - Planned);
        _parts.ColumnDefinitions =
        [
            new ColumnDefinition(new GridLength(Eaten, GridUnitType.Star)),
            new ColumnDefinition(new GridLength(Planned, GridUnitType.Star)),
            new ColumnDefinition(new GridLength(rest, GridUnitType.Star))
        ];
    }
}
