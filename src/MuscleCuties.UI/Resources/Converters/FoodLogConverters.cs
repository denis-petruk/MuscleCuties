using Microsoft.Maui.Controls;

namespace MuscleCuties.UI.Resources.Converters;

/// <summary>Title for the food entry sheet: "edit" when an entry is open, "log" when adding one.</summary>
public class BoolToEditTitleConverter : IValueConverter
{
    /// <summary>Picks the localized title from whether an existing entry is being edited.</summary>
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is true
            ? UiTextCatalog.Get("Nutrition_FoodLog_EditEntryTitle")
            : UiTextCatalog.Get("Nutrition_FoodLog_LogEntryTitle");
    }

    /// <summary>Not supported: the title is display only.</summary>
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
