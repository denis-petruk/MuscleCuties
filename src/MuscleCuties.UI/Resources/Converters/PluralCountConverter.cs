using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Xaml;

namespace MuscleCuties.UI.Resources.Converters;

/// <summary>Renders a count through the catalog's plural family, so a card says "1 exercise" and
/// "6 упражнений" instead of the wrong form.</summary>
public sealed class PluralCountConverter : IValueConverter, IMarkupExtension<IValueConverter>
{
    /// <summary>Formats the count with the plural family named by the parameter; a value that is not a
    /// positive whole number is shown unchanged so a missing count never disappears.</summary>
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (!int.TryParse(System.Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var count) || count <= 0)
            return value ?? string.Empty;
        return UiTextCatalog.FormatPlural(parameter as string ?? string.Empty, count);
    }

    /// <summary>Not supported: the formatted text is display only.</summary>
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException("Plural count text cannot be written to source state.");

    /// <summary>Returns the converter itself for XAML markup usage.</summary>
    public IValueConverter ProvideValue(IServiceProvider serviceProvider) => this;

    object IMarkupExtension.ProvideValue(IServiceProvider serviceProvider) => this;
}
