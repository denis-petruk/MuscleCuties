using System.Globalization;
using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.Core.Models.Nutrition.Planning;
using MuscleCuties.UI.Services.Nutrition;

namespace MuscleCuties.UI.Models.UI.Nutrition;

/// <summary>Finds a planner food in the catalog shipped with the app, for its icon and its kitchen measure. Names come from the data, so a renamed food needs no change here.</summary>
public static class PlanFoodLookup
{
    private const float MinimumPictureShare = 0.12f;
    private const int PicturesPerDish = 3;
    // Share is weight plus energy, two in all, so a food the dish is built on wins over a slightly larger side.
    private const float ProteinBonus = 0.3f;
    private const string Olives = "olives_ripe_canned";

    // Dish names that promise a food without saying it.
    private static readonly (string Word, string Food)[] ImpliedFoods =
    [
        ("omelette", "egg"), ("frittata", "egg"), ("shakshuka", "egg"), ("toast", "bread"), ("toastie", "bread"),
        ("sandwich", "bread"), ("spaghetti", "pasta"), ("oatmeal", "oat"), ("chocolate", "cocoa"),
        ("beef", "sirloin"), ("congee", "rice"), ("chana", "chickpeas")
    ];

    // The same for the words she says or types in Russian; the ending varies.
    private static readonly (string Stem, string Food)[] ImpliedFoodsRu =
        [("тост", "хлеб"), ("бутерброд", "хлеб"), ("омлет", "яйцо"), ("яичниц", "яйцо"), ("овсянк", "овсяные хлопья"), ("спагетти", "паста")];

    /// <summary>The plain food behind a one-word dish such as "toast" or "тост", or null.</summary>
    public static string? ImpliedFood(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var words = Words(name);
        return ImpliedFoods.FirstOrDefault(item => words.ContainsKey(Stem(item.Word))).Food ??
               ImpliedFoodsRu.FirstOrDefault(item => words.Keys.Any(word => word.StartsWith(item.Stem, StringComparison.Ordinal))).Food;
    }

    // Words of a food's name that say how it is prepared or what colour it is, not what it is.
    private static readonly HashSet<string> PlainWords = new("""
        raw cooked dry dried fresh baked roast boiled canned drained light lean low fat free fat-free gluten gluten-free
        whole white green red black brown yellow dark sweet sliced ground crushed peeled unsweetened sugar-free with without
        and in of soy sauce style paste seeds vitamin plain
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Stem), StringComparer.Ordinal);

    // Words an outside name adds for the category alone ("Fish, salmon"): the picture is judged by the rest.
    private static readonly HashSet<string> GenericWords = new(StringComparer.Ordinal) { Stem("fish"), Stem("meat") };

    private static readonly Lazy<MealPlanCatalog?> Catalog = new(() =>
    {
        try
        {
            return MealPlanCatalog.Embedded;
        }
        catch (Exception ex)
        {
            // Without the catalog dishes keep their grams and their plain icon.
            Trace.WriteLine($"[Nutrition] The food catalog could not be read ({ex.GetType().Name}).");
            return null;
        }
    });

    private static readonly Lazy<IReadOnlyDictionary<string, PlanFood>> ByName = new(() =>
    {
        var foods = new Dictionary<string, PlanFood>(StringComparer.OrdinalIgnoreCase);
        foreach (var food in MealPlanCatalog.EmbeddedFoods)
        {
            foods.TryAdd(food.Name, food);
            foods.TryAdd(food.NameRu, food);
        }
        foreach (var food in MealPlanCatalog.EmbeddedFoods)
        {
            if (KitchenFoodNames.Find(food.Slug) is not { } kitchen) continue;
            foods.TryAdd(kitchen.Name, food);
            foods.TryAdd(kitchen.NameRu, food);
        }
        return foods;
    });

    private static readonly Lazy<Dictionary<string, string>> SeedCodesWithIcon = new(() =>
        FoodIconMap.All.ToDictionary(entry => entry.Slug, entry => entry.SeedCode, StringComparer.Ordinal));

    // Catalog groups that make a dish what it is; vegetables, grains and sauces go around them.
    private static readonly HashSet<string> ProteinGroups = new(StringComparer.Ordinal)
        { "Meat", "Poultry", "Fish", "Shellfish", "Egg", "Legume", "Plant protein" };

    // Foods that season a dish and are not what is on the plate.
    private static readonly HashSet<string> SeasoningGroups = new(StringComparer.Ordinal)
        { "Fat", "Condiment", "Spice herb", "Sweetener", "Beverage", "Supplement" };

    // Two foods with nearly the same drawing; a dish shows it once.
    private static readonly Lazy<Dictionary<string, string>> LooksLike = new(() => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [SeedCodesWithIcon.Value["greek_yogurt_plain_2"]] = SeedCodesWithIcon.Value["greek_yogurt_plain_nonfat"],
        [SeedCodesWithIcon.Value["certified_gluten_free_rolled_oats_dry"]] = SeedCodesWithIcon.Value["oats_rolled_dry"]
    });

    /// <summary>Reads the catalog away from the screen, so the first menu does not wait for it.</summary>
    public static void Warm() => _ = Task.Run(() => (ByName.Value.Count, Catalog.Value));

    /// <summary>The food behind a full or kitchen name in either language, or null.</summary>
    public static PlanFood? Find(string? name) =>
        !string.IsNullOrWhiteSpace(name) && ByName.Value.TryGetValue(name.Trim(), out var food) ? food : null;

    /// <summary>What a cook calls the food in the app language; a name the catalog does not know stays as it is.</summary>
    public static string KitchenName(string name) => Find(name) is { } food ? KitchenName(food) : name;

    /// <summary>What a cook calls the food in the app language.</summary>
    public static string KitchenName(PlanFood food)
    {
        ArgumentNullException.ThrowIfNull(food);
        return KitchenFoodNames.Find(food.Slug) is { } kitchen
            ? DisplayName(kitchen.Name, kitchen.NameRu) : DisplayName(food.Name, food.NameRu);
    }

    /// <summary>The seed code whose drawing shows this food: its own, or one that looks the same on a plate. Null when
    /// nothing in the set is a true picture of it; a wrong picture is worse than none.</summary>
    public static string? PictureSeedCode(PlanFood? food)
    {
        if (food is null) return null;
        var slug = SeedCodesWithIcon.Value.ContainsKey(food.Slug) ? food.Slug : KitchenFoodNames.Find(food.Slug)?.Picture;
        return slug is null ? null : SeedCodesWithIcon.Value.GetValueOrDefault(slug);
    }

    /// <summary>The pictures of a dish, the main one first: the foods in its name, then its largest foods by weight and
    /// energy, three in all. Empty when nothing in the dish is drawn.</summary>
    public static IReadOnlyList<string> PictureSeedCodes(MealSuggestionItem? dish)
    {
        return dish is null ? [] : MainPictures(LoggedMealName.EnglishTitle(dish.ConceptName),
            dish.Components.Select(item => (Find(item.Name), item.Name, item.Grams, item.CaloriesForAmount)));
    }

    /// <summary>The same pictures for a dish of the catalog, from its usual amounts.</summary>
    public static IReadOnlyList<string> PictureSeedCodes(PlanRecipe recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        return MainPictures(recipe.Name, recipe.Ingredients
            .Select(item => (Food: Catalog.Value?.FoodsBySlug.GetValueOrDefault(item.Food), item.Typical))
            .Where(item => item.Food is not null)
            .Select(item => (item.Food, item.Food!.Name, item.Typical,
                (item.Food.Per100g[(int)PlanNutrient.Calories] ?? 0f) * item.Typical / 100f)));
    }

    /// <summary>The same pictures for a meal she put together, from its foods and their weights.</summary>
    public static IReadOnlyList<string> PictureSeedCodes(string mealName, IEnumerable<FoodHistoryIngredient> foods)
    {
        ArgumentNullException.ThrowIfNull(foods);
        return MainPictures(mealName, foods.Select(item => (Food: Find(item.Name), item.Name, item.Grams))
            .Select(item => (item.Food, item.Name, item.Grams,
                (item.Food?.Per100g[(int)PlanNutrient.Calories] ?? 0f) * item.Grams / 100f)));
    }

    private static List<string> MainPictures(string dishName, IEnumerable<(PlanFood? Food, string Name, float Grams, float Calories)> foods)
    {
        var title = Words(dishName);
        foreach (var (word, food) in ImpliedFoods)
            if (title.TryGetValue(Stem(word), out var place)) title.TryAdd(Stem(food), place);
        var all = foods.ToList();
        var grams = Math.Max(1f, all.Sum(item => item.Grams));
        var calories = Math.Max(1f, all.Sum(item => item.Calories));
        return all
            .Where(item => item.Food is not null && (item.Food.Slug == Olives || !SeasoningGroups.Contains(item.Food.Group)))
            .Select(item => (Picture: PictureSeedCode(item.Food), IsProtein: ProteinGroups.Contains(item.Food!.Group),
                Share: (item.Grams / grams) + (item.Calories / calories), Place: PlaceInTitle(item.Food, title)))
            .Where(item => item.Picture is not null && (item.Place is not null || item.Share >= MinimumPictureShare))
            .OrderByDescending(item => item.Place is not null)
            .ThenByDescending(item => item.Share + (item.IsProtein ? ProteinBonus : 0f))
            .DistinctBy(item => LooksLike.Value.GetValueOrDefault(item.Picture!, item.Picture!), StringComparer.Ordinal)
            .Take(PicturesPerDish)
            // In front goes the first food of the name, unless it is only a sprinkle.
            .OrderBy(item => item.Share >= MinimumPictureShare ? item.Place ?? int.MaxValue : int.MaxValue)
            .Select(item => item.Picture!)
            .ToList();
    }

    // "Cooked green beans" is in "chicken with green beans" for its beans, not for being green.
    private static int? PlaceInTitle(PlanFood food, Dictionary<string, int> title) =>
        Words(KitchenFoodNames.Find(food.Slug)?.Name ?? food.Name).Keys
            .Where(word => !PlainWords.Contains(word) && title.ContainsKey(word))
            .Select(word => (int?)title[word]).Min();

    /// <summary>The picture of a diary meal that is one catalog food, with or without its portion in the name; else null.</summary>
    public static string? MealSeedCode(string mealName)
    {
        ArgumentNullException.ThrowIfNull(mealName);
        var portion = mealName.LastIndexOf(',');
        return PictureSeedCode(Find(mealName) ?? (portion > 0 ? Find(mealName[..portion]) : null));
    }

    // Protein, grains, fruit and plant foods side by side, in the order most people reach for them.
    private static readonly (string Slug, float Grams)[] Everyday =
    [
        ("egg_whole_cooked_hard_boiled", 100f), ("chicken_breast_meat_only_cooked_roasted", 120f), ("greek_yogurt_plain_nonfat", 170f),
        ("oats_rolled_dry", 40f), ("brown_rice_cooked", 150f), ("banana_raw", 118f), ("salmon_cooked", 120f), ("whole_wheat_bread", 64f),
        ("cottage_cheese_low_fat", 150f), ("avocado_raw", 70f), ("firm_tofu_calcium_set", 120f), ("chickpeas_cooked", 120f)
    ];

    /// <summary>Everyday foods with a usual portion, those with a drawing first.</summary>
    public static IReadOnlyList<(PlanFood Food, float Grams)> CommonFoods()
    {
        if (Catalog.Value is not { } catalog) return [];
        return Everyday
            .Where(item => catalog.FoodsBySlug.ContainsKey(item.Slug))
            .Select(item => (Food: catalog.FoodsBySlug[item.Slug], item.Grams))
            .OrderByDescending(item => PictureSeedCode(item.Food) is not null)
            .ToList();
    }

    /// <summary>The catalog food behind a side, or null when this build does not know the side.</summary>
    public static PlanFood? SideFood(string sideId) =>
        Catalog.Value is { } catalog && catalog.Sides.FirstOrDefault(side => side.Id == sideId) is { } known
            ? catalog.FoodsBySlug.GetValueOrDefault(known.Food) : null;

    /// <summary>The food's name in the app language.</summary>
    /// <summary>An outside food's name as a cook reads it: USDA's "NFS" and "NS as to ..." tails are left out. The name that
    /// is logged keeps them.</summary>
    public static string DisplayFoodName(string name)
    {
        var parts = name.Split(',').Select(part => part.Trim()).Where(part => part.Length > 0 && !IsUsdaTail(part)).ToList();
        return parts.Count == 0 ? name : string.Join(", ", parts);
    }

    private static bool IsUsdaTail(string part) =>
        part.Equals("NFS", StringComparison.OrdinalIgnoreCase) || part.StartsWith("NS as to", StringComparison.OrdinalIgnoreCase);

    /// <summary>The words that tell a food apart, in one form and sorted, or null when a name has none left.</summary>
    private static string? Identity(string name)
    {
        var words = DisplayFoodName(name).Split((char[])[' ', ',', '-', '(', ')'], StringSplitOptions.RemoveEmptyEntries)
            .Select(Stem)
            .Where(word => !PlainWords.Contains(word) && !GenericWords.Contains(word))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        return words.Length == 0 ? null : string.Join(' ', words);
    }

    /// <summary>Every catalog food by its identity, with the drawing it has (null when none).</summary>
    private static readonly Lazy<Dictionary<string, string?[]>> PicturesByIdentity = new(() =>
        MealPlanCatalog.EmbeddedFoods
            .Select(food => (Identity: Identity(food.Name), Picture: PictureSeedCode(food)))
            .Where(item => item.Identity is not null)
            .GroupBy(item => item.Identity!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(item => item.Picture).ToArray(), StringComparer.Ordinal));

    /// <summary>The drawing of an outside food, judged by its name alone: only when exactly one catalog food has the same
    /// words and that food is drawn. Null otherwise, so the bowl stays; a wrong picture is worse than none.</summary>
    public static string? ExternalPictureSeedCode(string name) =>
        Identity(name) is { } key && PicturesByIdentity.Value.TryGetValue(key, out var pictures) && pictures is [{ } only]
            ? only
            : null;

    /// <summary>The display name of a catalog food in the app language.</summary>
    public static string DisplayName(string name, string nameRu) =>
        string.Equals(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, "ru", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(nameRu) ? nameRu : name;

    // Each word of a name in one form, with its place.
    private static Dictionary<string, int> Words(string text) => text
        .Split((char[])[' ', ',', '-', '(', ')'], StringSplitOptions.RemoveEmptyEntries)
        .Select((word, place) => (Word: Stem(word), Place: place))
        .DistinctBy(item => item.Word)
        .ToDictionary(item => item.Word, item => item.Place, StringComparer.Ordinal);

    // One form for "tomato" and "tomatoes", "berry" and "berries".
    private static string Stem(string word) => word.ToLowerInvariant().TrimEnd('s').TrimEnd('e').TrimEnd('i', 'y');
}
