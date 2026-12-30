using System.Text.RegularExpressions;

namespace MuscleCuties.UI.Models.UI.Nutrition;

/// <summary>Names of planned dishes and sides as people say them. The catalog also carries what to look for on the label
/// ("UV-exposed (vitamin D)"); that belongs in the recipe, not in a menu row. Only the shown text is shortened: the diary
/// and the server keep the catalog name.</summary>
public static partial class PlainName
{
    /// <summary>"Tofu scramble with UV mushrooms" without the "UV"; any other dish as it is.</summary>
    public static string Dish(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return VitaminMushrooms().Replace(UvMushrooms().Replace(name, string.Empty), "$1");
    }

    /// <summary>A side in a menu row: "Garlic mushrooms", "Orange juice", "Tempeh".</summary>
    public static string Side(string name)
    {
        var plain = AddedNutrients().Replace(SideInRecipe(name), string.Empty);
        var comma = plain.IndexOf(',', StringComparison.Ordinal);
        return comma > 0 ? plain[..comma] : plain;
    }

    /// <summary>A side inside the dish sheet, where the line under it says what the mushroom label must say.</summary>
    public static string SideInRecipe(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return UvExposed().Replace(name, string.Empty);
    }

    [GeneratedRegex(@"\bUV (?=mushroom)", RegexOptions.CultureInvariant)]
    private static partial Regex UvMushrooms();

    [GeneratedRegex(@"(гриб\w*) с витамином D", RegexOptions.CultureInvariant)]
    private static partial Regex VitaminMushrooms();

    [GeneratedRegex(@", (?:UV-exposed|обработанные УФ) \([^)]*\)$", RegexOptions.CultureInvariant)]
    private static partial Regex UvExposed();

    [GeneratedRegex(@" (?:with (?:added )?(?:calcium|vitamin)|с (?:кальцием|витамин)).*$", RegexOptions.CultureInvariant)]
    private static partial Regex AddedNutrients();
}
