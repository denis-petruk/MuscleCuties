using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.Core.Models.Nutrition.Planning;
using MuscleCuties.UI.Models.UI.Common;
using MuscleCuties.UI.Services.Nutrition;

namespace MuscleCuties.UI.Models.UI.Nutrition;

/// <summary>The one kind of picture every food list uses: a food's drawing, or a dish's main foods together.</summary>
public static class FoodTileArt
{
    private static readonly Dictionary<string, FoodIconEntry> Icons =
        FoodIconMap.All.ToDictionary(entry => entry.SeedCode, StringComparer.Ordinal);

    private static readonly Dictionary<string, FoodCategoryIconEntry> Categories =
        FoodCategoryIconMap.All.ToDictionary(entry => entry.Category, StringComparer.Ordinal);

    // Left, top and size of each food on the round plate, the first food in front.
    private static readonly (double X, double Y, double Size)[] Pair = [(0.42, 0.38, 0.52), (0.06, 0.12, 0.52)];
    private static readonly (double X, double Y, double Size)[] Trio = [(0.25, 0.45, 0.5), (0.07, 0.1, 0.44), (0.49, 0.1, 0.44)];

    /// <summary>The bowl, for a meal whose foods the app does not know or cannot draw.</summary>
    public static TileArt Bowl { get; } = new([new TileArtLayer("meal_bowl", 0.15, 0.15, 0.7)]);

    /// <summary>The picture of one food; null or an undrawn food shows the bowl.</summary>
    public static TileArt ForFood(PlanFood? food) => For(PlanFoodLookup.PictureSeedCode(food) is { } code ? [code] : []);

    /// <summary>The picture of the food with this seed code.</summary>
    public static TileArt ForFood(string? seedCode) => ForFood(CatalogFoodSearch.Find(seedCode));

    /// <summary>An outside food's drawing, from its name alone; the bowl unless one drawn catalog food is the same food.</summary>
    public static TileArt ForExternalFood(string name) =>
        For(PlanFoodLookup.ExternalPictureSeedCode(name) is { } code ? [code] : []);

    /// <summary>A searched or scanned product: its own catalog drawing, else its category's, else by its name.</summary>
    public static TileArt ForProduct(string? seedCode, string name, string? category)
    {
        if (CatalogFoodSearch.Find(seedCode) is { } food) return ForFood(food);
        if (category is not null && Categories.GetValueOrDefault(category) is { } entry && entry.Drawing != Bowl.Layers[0].Name)
            return new TileArt([new TileArtLayer(entry.Drawing, 0.15, 0.15, 0.7, IsShared: entry.SharedAcrossAppearances)]);
        return seedCode is null ? ForExternalFood(name) : Bowl;
    }

    /// <summary>The picture of a planned dish.</summary>
    public static TileArt ForDish(MealSuggestionItem? dish) => For(PlanFoodLookup.PictureSeedCodes(dish));

    /// <summary>The picture of a diary meal by the name it was logged under.</summary>
    public static TileArt ForLoggedMeal(string name) => For(LoggedMealName.PictureSeedCodes(name));

    /// <summary>The picture of one diary entry: its food, the dish it was logged as, or the foods it was put together from.</summary>
    public static TileArt ForEntry(FoodLogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.CatalogFood is { } food) return ForFood(food);
        var dish = LoggedMealName.PictureSeedCodes(entry.Name);
        return For(dish.Count > 0 ? dish : PlanFoodLookup.PictureSeedCodes(entry.Name, entry.Ingredients));
    }

    /// <summary>One to three drawings on one tile, the main one in front.</summary>
    public static TileArt For(IReadOnlyList<string> seedCodes)
    {
        ArgumentNullException.ThrowIfNull(seedCodes);
        var icons = seedCodes.Select(code => Icons.GetValueOrDefault(code)).OfType<FoodIconEntry>().Take(Trio.Length).ToList();
        if (icons.Count == 0) return Bowl;
        if (icons.Count == 1) return new TileArt([Layer(icons[0], (0.15, 0.15, 0.7))]);
        var places = icons.Count == 2 ? Pair : Trio;
        return new TileArt(icons.Select((icon, index) => Layer(icon, places[index])).Reverse().ToList());
    }

    private static TileArtLayer Layer(FoodIconEntry icon, (double X, double Y, double Size) place) =>
        new($"food_{icon.Slug}", place.X, place.Y, place.Size, IsShared: icon.SharedAcrossAppearances);
}
