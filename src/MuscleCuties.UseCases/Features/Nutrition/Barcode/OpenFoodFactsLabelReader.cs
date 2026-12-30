using System.Globalization;
using System.Net;
using System.Text.Json;

namespace MuscleCuties.UseCases.Features.Nutrition.Barcode;

/// <summary>
/// Reads an Open Food Facts product answer (API v2). Its volunteers type the labels, so every number is checked: an
/// impossible value is dropped, and energy that does not fit the macros drops all four, because either may be the typo.
/// Open Food Facts states every nutrient in grams per 100 g; "nutriments_estimated" is a guess and is never read.
/// </summary>
public static class OpenFoodFactsLabelReader
{
    /// <summary>The fields to ask for; nothing else about the product is needed.</summary>
    public const string RequestedFields =
        "product_name,product_name_en,product_name_ru,brands,serving_size,serving_quantity,serving_quantity_unit,product_quantity_unit,nutriments";

    private const float KilojoulesPerKilocalorie = 4.184f;
    // Pure fat has 900 kcal in 100 g; nothing edible has more.
    private const float MaximumCalories = 905f;
    private const float MaximumGrams = 100f;
    // Labels round each value, so the parts of 100 g may add up to a little more.
    private const float MaximumMacroSum = 105f;
    private const float CaloriesPerGramOfProteinOrCarbs = 4f;
    private const float CaloriesPerGramOfFat = 9f;
    private const float CaloriesPerGramOfFiber = 2f;
    private const float CaloriesPerGramOfAlcohol = 7f;
    private const float GramsPerMillilitreOfAlcohol = 0.789f;
    private const float EnergyToleranceShare = 0.2f;
    private const float MinimumEnergyTolerance = 20f;
    private const float MinimumServingGrams = 1f;
    private const float MaximumServingGrams = 1500f;
    private const int MaximumNameLength = 120;
    private const float MilligramsPerGram = 1_000f;
    private const float MicrogramsPerGram = 1_000_000f;

    /// <summary>The label in the answer, or null when the product is unknown.</summary>
    /// <exception cref="JsonException">The answer is not a product answer.</exception>
    public static PackagedFoodLabel? Read(string json, bool prefersRussian)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException("The product answer is not an object.");
        if (!root.TryGetProperty("product", out var product) || product.ValueKind != JsonValueKind.Object)
            return null;

        var brand = Text(product, "brands")?.Split(',', 2)[0].Trim() is { Length: > 0 } first ? first : null;
        var name = (prefersRussian ? Text(product, "product_name_ru") : null)
                   ?? Text(product, "product_name_en") ?? Text(product, "product_name") ?? Text(product, "product_name_ru");
        var label = new PackagedFoodLabel(name, brand)
        {
            ServingGrams = Serving(product),
            IsSoldInMillilitres = IsMillilitres(product, "product_quantity_unit") || IsMillilitres(product, "serving_quantity_unit")
        };
        return product.TryGetProperty("nutriments", out var nutriments) && nutriments.ValueKind == JsonValueKind.Object
            ? WithNutrients(label, nutriments)
            : label;
    }

    private static PackagedFoodLabel WithNutrients(PackagedFoodLabel label, JsonElement nutriments)
    {
        var calories = Within(Number(nutriments, "energy-kcal_100g")
                              ?? (Number(nutriments, "energy-kj_100g") ?? Number(nutriments, "energy_100g")) / KilojoulesPerKilocalorie,
            MaximumCalories);
        var protein = Grams(nutriments, "proteins");
        var carbs = Grams(nutriments, "carbohydrates");
        var fats = Grams(nutriments, "fat");
        var fiber = Grams(nutriments, "fiber");
        if (!EnergyFitsMacros(nutriments, calories, protein, carbs, fats, fiber))
            return label;

        return label with
        {
            Calories = calories,
            Protein = protein,
            Carbs = carbs,
            Fats = fats,
            Fiber = fiber,
            Iron = Small(nutriments, "iron", MilligramsPerGram, 500f),
            Calcium = Small(nutriments, "calcium", MilligramsPerGram, 10_000f),
            Magnesium = Small(nutriments, "magnesium", MilligramsPerGram, 5_000f),
            Zinc = Small(nutriments, "zinc", MilligramsPerGram, 500f),
            Potassium = Small(nutriments, "potassium", MilligramsPerGram, 20_000f),
            VitaminA = Small(nutriments, "vitamin-a", MicrogramsPerGram, 50_000f),
            VitaminB6 = Small(nutriments, "vitamin-b6", MilligramsPerGram, 500f),
            Folate = Small(nutriments, "vitamin-b9", MicrogramsPerGram, 50_000f)
                     ?? Small(nutriments, "folates", MicrogramsPerGram, 50_000f),
            VitaminB12 = Small(nutriments, "vitamin-b12", MicrogramsPerGram, 5_000f),
            VitaminC = Small(nutriments, "vitamin-c", MilligramsPerGram, 50_000f),
            VitaminD = Small(nutriments, "vitamin-d", MicrogramsPerGram, 5_000f)
        };
    }

    /// <summary>False when all four are stated and cannot belong to one food. European labels leave fibre out of the
    /// carbohydrate and American ones count it in, so both readings are allowed; so are sweeteners and alcohol.</summary>
    private static bool EnergyFitsMacros(JsonElement nutriments, float? calories, float? protein, float? carbs, float? fats, float? fiber)
    {
        if ((protein ?? 0f) + (carbs ?? 0f) + (fats ?? 0f) > MaximumMacroSum)
            return false;
        if (calories is not { } energy || protein is not { } p || carbs is not { } c || fats is not { } f)
            return true;

        var barelyDigested = (fiber ?? 0f) + (Grams(nutriments, "polyols") ?? 0f);
        var alcohol = (Grams(nutriments, "alcohol") ?? 0f) * GramsPerMillilitreOfAlcohol * CaloriesPerGramOfAlcohol;
        var fixedPart = p * CaloriesPerGramOfProteinOrCarbs + f * CaloriesPerGramOfFat + alcohol;
        var least = fixedPart + Math.Max(0f, c - barelyDigested) * CaloriesPerGramOfProteinOrCarbs;
        var most = fixedPart + c * CaloriesPerGramOfProteinOrCarbs + (fiber ?? 0f) * CaloriesPerGramOfFiber;
        var tolerance = Math.Max(MinimumEnergyTolerance, energy * EnergyToleranceShare);
        return energy >= least - tolerance && energy <= most + tolerance;
    }

    private static bool IsMillilitres(JsonElement product, string field) =>
        string.Equals(Text(product, field), "ml", StringComparison.OrdinalIgnoreCase);

    /// <summary>A stated serving in grams or millilitres; a serving in pieces, or one of 0 or 5000 g, is not usable.</summary>
    private static float? Serving(JsonElement product)
    {
        var unit = Text(product, "serving_quantity_unit")?.ToLowerInvariant();
        return unit is null or "g" or "ml" && Number(product, "serving_quantity") is { } quantity &&
               quantity is >= MinimumServingGrams and <= MaximumServingGrams
            ? quantity
            : null;
    }

    private static float? Grams(JsonElement nutriments, string nutrient) =>
        Within(Number(nutriments, nutrient + "_100g"), MaximumGrams);

    private static float? Small(JsonElement nutriments, string nutrient, float unitsPerGram, float maximum) =>
        Within(Number(nutriments, nutrient + "_100g") * unitsPerGram, maximum) is { } value ? MathF.Round(value, 3) : null;

    private static float? Within(float? value, float maximum) => value is >= 0f && value <= maximum ? value : null;

    /// <summary>A number, which older entries store as text.</summary>
    private static float? Number(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value))
            return null;
        var read = value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetSingle(out var number) => number,
            JsonValueKind.String when float.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => number,
            _ => float.NaN
        };
        return float.IsFinite(read) ? read : null;
    }

    private static string? Text(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            return null;
        var text = string.Join(' ', WebUtility.HtmlDecode(value.GetString()!)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length switch { 0 => null, > MaximumNameLength => text[..MaximumNameLength].TrimEnd(), _ => text };
    }
}
