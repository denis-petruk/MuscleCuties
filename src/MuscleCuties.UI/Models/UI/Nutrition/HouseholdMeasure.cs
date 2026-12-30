using System.Globalization;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;

namespace MuscleCuties.UI.Models.UI.Nutrition;

/// <summary>Turns a weight into a kitchen measure ("≈ ½ cup", "≈ 2 tbsp") for the catalog foods whose portion weights USDA
/// FoodData Central reports. A food without a reported portion, or a weight that no simple measure fits, stays in grams.</summary>
public static class HouseholdMeasure
{
    private const float TablespoonsPerCup = 16f;
    private const float TeaspoonsPerTablespoon = 3f;
    // A measure further than this from the real weight would mislead more than it helps.
    private const float LargestRoundingError = 0.15f;

    private enum Unit { Cup, Tablespoon, Slice, Piece, Clove }

    /// <summary>Grams of one unit, from the food's own USDA record (foodPortions).</summary>
    private static readonly Dictionary<string, (Unit Unit, float Grams)> Portions = new(StringComparer.Ordinal)
    {
        ["carrot_raw"] = (Unit.Piece, 61f),
        ["olive_oil"] = (Unit.Tablespoon, 13.5f),
        ["oats_rolled_dry"] = (Unit.Cup, 81f),
        ["eggs_whole_raw"] = (Unit.Piece, 50f),
        ["egg_whole_cooked_hard_boiled"] = (Unit.Piece, 50f),
        ["egg_white_raw_fresh"] = (Unit.Piece, 33f),
        ["spinach_raw"] = (Unit.Cup, 30f),
        ["cannellini_beans_cooked"] = (Unit.Cup, 179f),
        ["black_beans_cooked"] = (Unit.Cup, 172f),
        ["chickpeas_cooked"] = (Unit.Cup, 164f),
        ["lentils_cooked"] = (Unit.Cup, 198f),
        ["pinto_beans_cooked"] = (Unit.Cup, 171f),
        ["kidney_beans_red_mature_seeds_cooked_boiled"] = (Unit.Cup, 177f),
        ["beans_navy_mature_seeds_cooked_boiled"] = (Unit.Cup, 182f),
        ["peas_green_cooked_boiled"] = (Unit.Cup, 160f),
        ["edamame_frozen_prepared"] = (Unit.Cup, 155f),
        ["quinoa_cooked"] = (Unit.Cup, 185f),
        ["quinoa_uncooked"] = (Unit.Cup, 170f),
        ["brown_rice_cooked"] = (Unit.Cup, 202f),
        ["rice_white_long_grain_enriched_cooked"] = (Unit.Cup, 158f),
        ["rice_wild_cooked"] = (Unit.Cup, 164f),
        ["couscous_cooked"] = (Unit.Cup, 157f),
        ["couscous_dry"] = (Unit.Cup, 173f),
        ["bulgur_cooked"] = (Unit.Cup, 182f),
        ["buckwheat_groats_cooked"] = (Unit.Cup, 168f),
        ["polenta_cooked_corn_grits_yellow_regular_and_quick_enriched"] = (Unit.Cup, 233f),
        ["corn_sweet_yellow_cooked_boiled"] = (Unit.Cup, 149f),
        ["tomato_paste"] = (Unit.Tablespoon, 16f),
        ["crushed_tomatoes_canned"] = (Unit.Cup, 242f),
        ["tomatoes_red_canned_whole_no_salt_added"] = (Unit.Cup, 240f),
        ["salsa_no_sugar_added"] = (Unit.Tablespoon, 18f),
        ["red_bell_pepper_raw"] = (Unit.Cup, 149f),
        ["peppers_sweet_green_raw"] = (Unit.Piece, 119f),
        ["kale_raw"] = (Unit.Cup, 21f),
        ["broccoli_raw"] = (Unit.Cup, 91f),
        ["broccoli_cooked_boiled_drained"] = (Unit.Cup, 156f),
        ["cauliflower_raw"] = (Unit.Cup, 107f),
        ["cauliflower_cooked_boiled_drained"] = (Unit.Cup, 124f),
        ["asparagus_cooked_boiled_drained"] = (Unit.Cup, 180f),
        ["beans_snap_green_cooked_boiled_drained"] = (Unit.Cup, 125f),
        ["cabbage_raw"] = (Unit.Cup, 70f),
        ["squash_summer_zucchini_includes_skin_raw"] = (Unit.Cup, 124f),
        ["squash_winter_butternut_cooked_baked"] = (Unit.Cup, 205f),
        ["cucumber_with_peel_raw"] = (Unit.Cup, 104f),
        ["spinach_cooked_boiled_drained"] = (Unit.Cup, 180f),
        ["kale_cooked_boiled_drained"] = (Unit.Cup, 118f),
        ["sweet_potato_raw"] = (Unit.Cup, 133f),
        ["sweet_potato_baked"] = (Unit.Piece, 114f),
        ["white_potato_baked"] = (Unit.Piece, 173f),
        ["tomato_raw"] = (Unit.Piece, 123f),
        ["onion_raw"] = (Unit.Piece, 110f),
        ["garlic_raw"] = (Unit.Clove, 3f),
        ["lettuce_romaine"] = (Unit.Cup, 47f),
        ["banana_raw"] = (Unit.Piece, 118f),
        ["oranges_raw_navel"] = (Unit.Piece, 140f),
        ["kiwifruit_green_raw"] = (Unit.Piece, 69f),
        ["apples_raw_without_skin"] = (Unit.Piece, 161f),
        ["pears_raw"] = (Unit.Piece, 178f),
        ["dates_medjool"] = (Unit.Piece, 24f),
        ["blueberries_raw"] = (Unit.Cup, 148f),
        ["strawberries_raw"] = (Unit.Cup, 152f),
        ["raspberries_raw"] = (Unit.Cup, 123f),
        ["mangos_raw"] = (Unit.Cup, 165f),
        ["pineapple_raw_all_varieties"] = (Unit.Cup, 165f),
        ["grapes_red_or_green_raw"] = (Unit.Cup, 151f),
        ["fortified_soy_milk_unsweetened"] = (Unit.Cup, 243f),
        ["almond_milk_unsweetened_shelf_stable"] = (Unit.Cup, 262f),
        ["milk_whole_3_25_milkfat_with_added_vitamin_d"] = (Unit.Cup, 244f),
        ["milk_reduced_fat_1_milkfat_with_added_vitamin_a_and_vitamin_d"] = (Unit.Cup, 244f),
        ["kefir_low_fat_plain"] = (Unit.Cup, 243f),
        ["yogurt_plain_nonfat_closest_usda_match_for_skyr"] = (Unit.Cup, 245f),
        ["cottage_cheese_low_fat"] = (Unit.Cup, 226f),
        ["cheese_ricotta_part_skim_milk"] = (Unit.Cup, 246f),
        ["cheese_feta"] = (Unit.Cup, 150f),
        ["butter_without_salt"] = (Unit.Tablespoon, 14.2f),
        ["whole_wheat_bread"] = (Unit.Slice, 32f),
        ["bread_gluten_free_white"] = (Unit.Slice, 35f),
        ["bread_wheat_plain"] = (Unit.Slice, 29f),
        ["bread_multigrain_whole_grain"] = (Unit.Slice, 41f),
        ["flour_tortilla_whole_wheat"] = (Unit.Piece, 41f),
        ["tortillas_ready_to_bake_or_fry_corn"] = (Unit.Piece, 24f),
        ["tortillas_ready_to_bake_or_fry_flour_shelf_stable"] = (Unit.Piece, 49f),
        ["bread_pita_white_enriched"] = (Unit.Piece, 60f),
        ["hummus"] = (Unit.Tablespoon, 15f),
        ["honey"] = (Unit.Tablespoon, 21f),
        ["maple_syrup"] = (Unit.Tablespoon, 20f),
        ["peanut_butter_natural"] = (Unit.Tablespoon, 16f),
        ["nuts_almond_butter_plain"] = (Unit.Tablespoon, 16f),
        ["sesame_seed_paste_tahini"] = (Unit.Tablespoon, 15f),
        ["seeds_sesame_seeds_whole_dried"] = (Unit.Tablespoon, 9f),
        ["seeds_hemp_seed_hulled"] = (Unit.Tablespoon, 10f),
        ["pumpkin_seeds"] = (Unit.Cup, 129f),
        ["seeds_sunflower_seed_kernels_dried"] = (Unit.Cup, 140f),
        ["cocoa_dry_powder_unsweetened"] = (Unit.Tablespoon, 5.4f),
        ["nuts_coconut_milk_raw_liquid_expressed_from_grated_flesh"] = (Unit.Cup, 240f),
        ["pesto_sauce"] = (Unit.Cup, 252f),
        ["oil_sesame_salad_or_cooking"] = (Unit.Tablespoon, 13.6f),
        ["soy_sauce_made_from_soy_and_wheat_shoyu"] = (Unit.Tablespoon, 16f),
        ["tamari_gluten_free_soy_sauce"] = (Unit.Tablespoon, 18f),
        ["vinegar_balsamic"] = (Unit.Tablespoon, 16f),
        ["apple_cider_vinegar"] = (Unit.Tablespoon, 14.9f),
        ["miso_paste_white"] = (Unit.Tablespoon, 17f),
        ["lemon_juice_raw"] = (Unit.Cup, 244f),
        ["lime_juice_raw"] = (Unit.Cup, 242f),
        ["parsley_fresh"] = (Unit.Tablespoon, 3.8f)
    };

    private const float DefaultPortionGrams = 100f;
    private const float DefaultStepGrams = 10f;

    /// <summary>The amount a food starts with: one egg, one slice, one spoon of oil, otherwise 100 g.</summary>
    public static float PortionGrams(string? foodSlug) => CountedGrams(foodSlug) ?? DefaultPortionGrams;

    /// <summary>What one tap on minus or plus changes: a whole egg, slice or spoon, otherwise 10 g.</summary>
    public static float StepGrams(string? foodSlug) => CountedGrams(foodSlug) ?? DefaultStepGrams;

    private const float MillilitresPerCup = 240f;

    /// <summary>The weight of a spoken amount, or null when nobody measured this food that way.</summary>
    public static float? GramsOf(string? foodSlug, double amount, SpokenFoodUnit unit)
    {
        if (unit == SpokenFoodUnit.Gram) return Usable(amount);
        if (foodSlug is null || !Portions.TryGetValue(foodSlug, out var portion)) return null;

        double? cups = unit switch
        {
            SpokenFoodUnit.Cup => amount,
            SpokenFoodUnit.Tablespoon => amount / TablespoonsPerCup,
            SpokenFoodUnit.Teaspoon => amount / TeaspoonsPerTablespoon / TablespoonsPerCup,
            SpokenFoodUnit.Millilitre => amount / MillilitresPerCup,
            _ => null
        };
        return portion.Unit switch
        {
            Unit.Cup => Usable(cups * portion.Grams),
            Unit.Tablespoon => Usable(cups * TablespoonsPerCup * portion.Grams),
            // A slice of a tomato is not a tomato.
            Unit.Piece or Unit.Clove when unit == SpokenFoodUnit.Slice => null,
            _ => cups is null ? Usable(amount * portion.Grams) : null
        };

        static float? Usable(double? grams) => grams is > 0 and <= 5000 ? (float)grams : null;
    }

    private static float? CountedGrams(string? foodSlug) =>
        foodSlug is not null && Portions.TryGetValue(foodSlug, out var portion) && portion.Unit != Unit.Cup ? portion.Grams : null;

    /// <summary>The kitchen measure in the app language, or an empty string when grams alone are clearer.</summary>
    public static string Describe(string? foodSlug, float grams)
    {
        if (foodSlug is null || !float.IsFinite(grams) || grams <= 0f || !Portions.TryGetValue(foodSlug, out var portion))
            return string.Empty;

        return portion.Unit switch
        {
            Unit.Cup => Volume(grams / portion.Grams * TablespoonsPerCup),
            Unit.Tablespoon => Volume(grams / portion.Grams),
            _ => Measure(grams / portion.Grams, 0.5f, portion.Unit.ToString())
        };
    }

    private static string Volume(float tablespoons) => tablespoons switch
    {
        < 0.9f => Measure(tablespoons * TeaspoonsPerTablespoon, 0.5f, "Teaspoon"),
        < 3.5f => Measure(tablespoons, 0.5f, nameof(Unit.Tablespoon)),
        _ => Measure(tablespoons / TablespoonsPerCup, 0.25f, nameof(Unit.Cup))
    };

    private static string Measure(float amount, float step, string unit)
    {
        var rounded = MathF.Round(amount / step, MidpointRounding.AwayFromZero) * step;
        if (rounded <= 0f || MathF.Abs(rounded - amount) / amount > LargestRoundingError)
            return string.Empty;
        // Russian needs its own form for one, a part, two to four, and more.
        var form = rounded switch { 1f => "One", < 1f => "Part", < 5f => "Few", _ => "Many" };
        return UiTextCatalog.Format($"Nutrition_Household_{unit}{form}Format", Fraction(rounded));
    }

    /// <summary>"½", "1", "1½": halves and quarters as cooks write them.</summary>
    private static string Fraction(float value)
    {
        var whole = (int)value;
        var part = (int)MathF.Round((value - whole) * 4f) switch { 1 => "¼", 2 => "½", 3 => "¾", _ => string.Empty };
        return whole == 0 ? part : whole.ToString(CultureInfo.CurrentCulture) + part;
    }
}
