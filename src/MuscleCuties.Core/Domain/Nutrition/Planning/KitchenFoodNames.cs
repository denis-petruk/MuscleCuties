using System.Text.Json;

namespace MuscleCuties.Core.Domain.Nutrition.Planning;

/// <summary>What a cook calls a catalog food ("Cooked white rice"), next to the full name of its data record. Raw, cooked
/// and dry stay in the name where they change what the grams mean.</summary>
/// <param name="Slug">Slug of the food in foods.json.</param>
/// <param name="Name">English kitchen name.</param>
/// <param name="NameRu">Russian kitchen name.</param>
/// <param name="Picture">Slug of a close relative whose drawing this food borrows; null when it has its own or none fits.</param>
public sealed record KitchenFoodName(string Slug, string Name, string NameRu, string? Picture);

/// <summary>The kitchen names shipped with the catalog, read once from kitchen-names.json.</summary>
public static class KitchenFoodNames
{
    private static readonly Lazy<IReadOnlyDictionary<string, KitchenFoodName>> Names = new(() =>
    {
        using var document = JsonDocument.Parse(MealPlanCatalog.ReadResource("kitchen-names.json"));
        return document.RootElement.EnumerateArray().Select(element => new KitchenFoodName(
                element.GetProperty("slug").GetString()!,
                element.GetProperty("name").GetString()!,
                element.GetProperty("nameRu").GetString()!,
                element.TryGetProperty("picture", out var picture) ? picture.GetString() : null))
            .ToDictionary(name => name.Slug, StringComparer.Ordinal);
    });

    /// <summary>Every kitchen name.</summary>
    public static IReadOnlyCollection<KitchenFoodName> All => (IReadOnlyCollection<KitchenFoodName>)Names.Value.Values;

    /// <summary>The kitchen name of a catalog food, or null for a food that has none.</summary>
    public static KitchenFoodName? Find(string? slug) => slug is null ? null : Names.Value.GetValueOrDefault(slug);
}
