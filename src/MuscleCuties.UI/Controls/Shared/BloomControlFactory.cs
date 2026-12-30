using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Shapes;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>Small builders shared by the flat Bloom controls, so every control resolves the same
/// palette, type and geometry resources and repaints with the appearance.</summary>
internal static class BloomControlFactory
{
    /// <summary>A label bound to the named font, size and colour resources.</summary>
    public static Label CreateLabel(string? text, string fontResource, string sizeResource, string colorResource)
    {
        var label = new Label
        {
            Text = text ?? string.Empty,
            LineBreakMode = LineBreakMode.WordWrap
        };
        label.SetDynamicResource(Label.FontFamilyProperty, fontResource);
        label.SetDynamicResource(Label.FontSizeProperty, sizeResource);
        label.SetDynamicResource(Label.TextColorProperty, colorResource);
        return label;
    }

    /// <summary>A flat rounded surface with no shadow.</summary>
    public static Border Surface(string backgroundResource, double radius, Thickness padding)
    {
        var border = new Border
        {
            Padding = padding,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(radius) }
        };
        border.SetDynamicResource(VisualElement.BackgroundColorProperty, backgroundResource);
        return border;
    }
}
