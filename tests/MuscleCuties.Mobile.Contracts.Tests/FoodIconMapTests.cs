using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Models.Nutrition.Planning;
using MuscleCuties.Infrastructure.Cloud;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>Food icons by catalog seed code: one icon per catalog food, a group picture or the bowl for the rest, and
/// request ids that do not depend on the seed code.</summary>
public sealed class FoodIconMapTests
{
    private const string CarrotSeedCode = "urn:musclecuties:seed:v1:13beb208-be92-4686-9ace-babebc89f014";
    private static readonly string RepoRoot = FindRepoRoot();
    private static readonly string ImagesRoot = Path.Combine(RepoRoot, "src", "MuscleCuties.UI", "Resources", "Images");
    private static readonly string DesignRoot = Path.Combine(RepoRoot, "design-assets");

    [Fact]
    public void Every_icon_maps_to_exactly_one_catalog_food()
    {
        var path = Path.Combine(RepoRoot, "src", "MuscleCuties.Infrastructure.PostgreSql", "Persistence", "Seed",
            "CanonicalCatalogManifest.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var foods = document.RootElement.GetProperty("entityTypes").EnumerateArray()
            .First(entity => entity.GetProperty("entityType").GetString() == "FoodItem")
            .GetProperty("rows").EnumerateArray()
            .ToDictionary(row => row.GetProperty("seedCode").GetString()!, row => row.GetProperty("sourceName").GetString()!,
                StringComparer.Ordinal);

        Assert.Equal(115, FoodIconMap.All.Count);
        Assert.Equal(FoodIconMap.All.Count, FoodIconMap.All.Select(entry => entry.SeedCode).Distinct(StringComparer.Ordinal).Count());
        var catalog = FoodIconMap.All.Take(63).ToList();
        Assert.Equal(foods.Keys.Order(StringComparer.Ordinal), catalog.Select(entry => entry.SeedCode).Order(StringComparer.Ordinal));
        // The rest belong to foods only the planner knows.
        var planner = MealPlanCatalog.EmbeddedFoods.ToDictionary(food => food.SeedCode, food => food.Slug, StringComparer.Ordinal);
        Assert.All(FoodIconMap.All.Skip(63), entry => Assert.Equal(planner[entry.SeedCode], entry.Slug));
        // The slug is the reviewed catalog name, so a swapped pair of seed codes fails here.
        foreach (var entry in catalog)
            Assert.Equal(Regex.Replace(foods[entry.SeedCode].ToLowerInvariant(), "[^a-z0-9]+", "_").Trim('_'), entry.Slug);

        foreach (var isDay in new[] { true, false })
        {
            var files = FoodIconMap.All.Select(entry => entry.FileFor(isDay)).ToArray();
            Assert.Equal(files.Length, files.Distinct(StringComparer.Ordinal).Count());
        }
    }

    [Theory]
    [InlineData("off:4600000000000", "kefir", "category_kefir")]
    [InlineData("mfr:chobani:1", "yogurt", "food_greek_yogurt_plain_nonfat")]
    [InlineData(null, "pizza", "category_pizza")]
    [InlineData("off:4600000000000", "grocery", "meal_bowl")]
    [InlineData("off:4600000000000", null, "meal_bowl")]
    [InlineData(CarrotSeedCode, "kefir", "food_carrot_raw")]
    public void A_product_shows_its_category_drawing_unless_it_is_a_drawn_food(string? seedCode, string? category, string drawing) =>
        Assert.Equal(drawing, Assert.Single(FoodTileArt.ForProduct(seedCode, "Brand product", category).Layers).Name);

    [Fact]
    public void Every_category_drawing_is_bundled_in_both_appearances()
    {
        Assert.All(FoodCategoryIconMap.All, entry => Assert.All(
            entry.SharedAcrossAppearances ? ["day"] : new[] { "day", "dusk" },
            appearance => Assert.NotEmpty(Directory.GetFiles(ImagesRoot, $"{entry.Drawing}_{appearance}.*"))));
    }

    [Fact]
    public void Manifest_sources_and_Resources_agree_for_every_icon()
    {
        var manifest = File.ReadAllLines(Path.Combine(DesignRoot, "manifest.csv")).Skip(1)
            .Select(line => line.Split(','))
            .Where(fields => fields.Length > 7 && fields[1] == "food")
            .ToDictionary(fields => fields[0], fields => fields[7], StringComparer.Ordinal);
        var expected = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var entry in FoodIconMap.All)
        {
            foreach (var isDay in new[] { true, false })
            {
                var appearance = isDay ? "day" : "dusk";
                var resource = Path.ChangeExtension(entry.FileFor(isDay), ".svg");
                expected.Add(resource);
                var hash = Sha256(Path.Combine(ImagesRoot, resource));
                Assert.Equal(manifest[$"{appearance}/food_{entry.Slug}_{appearance}.svg"], hash);
                Assert.Equal(hash, Sha256(Path.Combine(DesignRoot, resource.EndsWith("_day.svg", StringComparison.Ordinal)
                    ? "day" : "dusk", resource)));
            }
        }

        Assert.Equal(5, FoodIconMap.All.Count(entry => entry.SharedAcrossAppearances));
        Assert.Equal(225, expected.Count);
        Assert.Equal(expected, Directory.GetFiles(ImagesRoot, "food_*").Select(file => Path.GetFileName(file)!)
            .Order(StringComparer.Ordinal));
        Assert.Equal(expected.Count, expected.Select(file => Sha256(Path.Combine(ImagesRoot, file)))
            .Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Every_category_has_a_drawing_that_ships_and_matches_its_source()
    {
        Assert.Equal(FoodCategoryIconMap.All.Count,
            FoodCategoryIconMap.All.Select(entry => entry.Category).Distinct(StringComparer.Ordinal).Count());
        var manifest = File.ReadAllLines(Path.Combine(DesignRoot, "manifest.csv")).Select(line => line.Split(','))
            .Where(fields => fields.Length > 7 && fields[1] == "food_category")
            .ToDictionary(fields => fields[0], fields => fields[7], StringComparer.Ordinal);
        var own = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var entry in FoodCategoryIconMap.All)
        {
            foreach (var appearance in new[] { "day", "dusk" })
            {
                var file = $"{entry.Drawing}_{appearance}.svg";
                Assert.Equal(appearance == "day" || !entry.SharedAcrossAppearances, File.Exists(Path.Combine(ImagesRoot, file)));
                if (!entry.Drawing.StartsWith("category_", StringComparison.Ordinal)) continue;
                own.Add(file);
                var hash = Sha256(Path.Combine(ImagesRoot, file));
                Assert.Equal(manifest[$"{appearance}/{file}"], hash);
                Assert.Equal(hash, Sha256(Path.Combine(DesignRoot, appearance, file)));
            }
        }

        Assert.Equal(own, Directory.GetFiles(ImagesRoot, "category_*").Select(file => Path.GetFileName(file)!)
            .Order(StringComparer.Ordinal));
        Assert.Equal(own.Count, manifest.Count);
    }

    [Fact]
    public void A_food_shows_a_true_picture_or_the_bowl_and_never_another_food()
    {
        var bowl = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var food in MealPlanCatalog.EmbeddedFoods)
        {
            var layer = Assert.Single(FoodTileArt.ForFood(food).Layers);
            foreach (var isDay in new[] { true, false })
                Assert.True(File.Exists(Path.Combine(ImagesRoot, Path.ChangeExtension(layer.FileFor(isDay), ".svg"))), food.Slug);
            if (layer.Name == "meal_bowl") bowl.Add(food.Slug);
        }

        // Foods nothing in the set truly looks like; a new one here is a gap to draw.
        Assert.Equal(
        [
            "arugula_rocket_raw", "basil_fresh", "bread_crumbs_dry_grated_plain_panko_substitute",
            "butter_without_salt", "chard_swiss_cooked_boiled_drained", "chicken_liver_cooked_pan_fried",
            "clams_cooked_moist_heat", "coffee_brewed", "coriander_cilantro_leaves_raw",
            "corn_sweet_yellow_cooked_boiled", "garlic_raw", "ginger_root_raw",
            "grapes_red_or_green_raw", "lamb_leg_lean_only_cooked_roasted", "leeks_raw",
            "lemon_juice_raw", "lime_juice_raw", "miso_paste_white",
            "mussels_blue_cooked_moist_heat", "nuts_cashew_nuts_raw", "oil_sesame_salad_or_cooking",
            "parsley_fresh", "pineapple_raw_all_varieties", "ready_to_eat_cereal_bran_flakes_fortified",
            "seeds_flaxseed", "seeds_sunflower_seed_kernels_dried", "soy_sauce_made_from_soy_and_wheat_shoyu",
            "squash_winter_butternut_cooked_baked", "tamari_gluten_free_soy_sauce", "tomatoes_sun_dried",
            "tuna_yellowfin_raw", "vinegar_balsamic", "wheat_flour_white_all_purpose_enriched_bleached"
        ], bowl);
        Assert.Equal("food_carrot_raw_dusk.png", Assert.Single(FoodTileArt.ForFood(CarrotSeedCode).Layers).FileFor(isDay: false));
        Assert.Equal(FoodTileArt.Bowl, FoodTileArt.ForFood("fdc:999999"));
        Assert.Equal(FoodTileArt.Bowl, FoodTileArt.ForFood((string?)null));
    }

    [Fact]
    public void Drawings_made_for_this_project_say_so_in_the_manifest()
    {
        var made = File.ReadAllLines(Path.Combine(DesignRoot, "manifest.csv")).Select(line => line.Split(','))
            .Where(fields => fields.Length == 10 && fields[1] == "food" && fields[8] == "drawn in code for this project")
            .Select(fields => fields[0]).Order(StringComparer.Ordinal);

        Assert.Equal(FoodIconMap.All.Skip(63).SelectMany(entry => new[]
            { $"day/food_{entry.Slug}_day.svg", $"dusk/food_{entry.Slug}_dusk.svg" }).Order(StringComparer.Ordinal), made);
    }

    [Fact]
    public void Every_catalog_dish_shows_two_or_three_of_its_foods()
    {
        // This one is a food and its seasoning.
        const string oneFood = "Roasted chickpeas with smoked paprika and cumin";

        Assert.All(MealPlanCatalog.Embedded.Recipes, recipe =>
        {
            var pictures = PlanFoodLookup.PictureSeedCodes(recipe);
            Assert.InRange(pictures.Count, recipe.Name == oneFood ? 1 : 2, 3);
            Assert.Equal(pictures.Count, pictures.Distinct(StringComparer.Ordinal).Count());
            var drawn = string.Join(' ', FoodTileArt.For(pictures).Layers.Select(layer => layer.Name));
            Assert.DoesNotMatch("olive_oil|vinegar|mustard|ketchup|sriracha|hot_sauce|honey|maple|meal_bowl", drawn);
        });
    }

    [Theory]
    [InlineData("Mushroom and spinach omelette")]
    [InlineData("Spinach and red pepper frittata")]
    [InlineData("Ham and cheddar omelette")]
    [InlineData("Shakshuka")]
    public void An_egg_dish_shows_its_eggs(string start)
    {
        var recipe = MealPlanCatalog.Embedded.Recipes.First(item => item.Name.StartsWith(start, StringComparison.Ordinal));

        Assert.Contains(FoodTileArt.For(PlanFoodLookup.PictureSeedCodes(recipe)).Layers, layer => layer.Name == "food_eggs_whole_raw");
    }

    [Theory]
    [InlineData("Ginger tempeh and mushroom stir-fry with broccoli", "broccoli_raw,mushrooms_uv_exposed_vitamin_d,tempeh")]
    [InlineData("Smoked paprika shrimp and rice with peas", "peas_green_cooked_boiled,brown_rice_cooked,shrimp_raw")]
    [InlineData("Peppered beef with mushrooms, spinach and roast potatoes", "mushrooms_uv_exposed_vitamin_d,white_potato_baked,beef_top_sirloin_lean_only_raw")]
    [InlineData("Mango and ginger yogurt parfait with pistachio", "nuts_pistachio_nuts_raw,mangos_raw,greek_yogurt_plain_2")]
    [InlineData("Greek yogurt with honey, walnuts and orange", "oranges_raw_navel,nuts_walnuts_english,greek_yogurt_plain_2")]
    [InlineData("Mediterranean lupin bean and potato salad with olives", "olives_ripe_canned,white_potato_baked,lupin_beans_cooked")]
    public void The_foods_that_name_a_dish_are_on_its_plate_in_both_languages(string name, string drawings)
    {
        var catalog = MealPlanCatalog.Embedded;
        var recipe = catalog.Recipes.Single(item => item.Name == name);
        var expected = drawings.Split(',').Select(slug => $"food_{slug}").Order(StringComparer.Ordinal).ToList();

        Assert.Equal(expected, FoodTileArt.ForLoggedMeal(recipe.Name).Layers.Select(layer => layer.Name).Order(StringComparer.Ordinal));
        Assert.Equal(FoodTileArt.ForLoggedMeal(recipe.Name), FoodTileArt.ForLoggedMeal(recipe.NameRu));
        var planned = (string title) => new MealSuggestionItem
        {
            ConceptName = title,
            Components = recipe.Ingredients.Select(item => (Food: catalog.FoodsBySlug[item.Food], item.Typical))
                .Select(item => new MealSuggestionComponentItem
                {
                    Name = item.Food.Name, Grams = item.Typical,
                    CaloriesForAmount = (item.Food.Per100g[(int)PlanNutrient.Calories] ?? 0f) * item.Typical / 100f
                }).ToList()
        };
        Assert.Equal(expected, FoodTileArt.ForDish(planned(recipe.NameRu)).Layers.Select(layer => layer.Name).Order(StringComparer.Ordinal));
        Assert.Equal(FoodTileArt.ForDish(planned(recipe.Name)), FoodTileArt.ForDish(planned(recipe.NameRu)));
    }

    [Fact]
    public void A_seed_code_is_written_only_when_present_and_then_belongs_to_the_batch_request_id()
    {
        var item = new LoggedFoodItemDto(Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.Empty,
            MealType.Lunch, "Carrot, raw", 100, "g", 1, 41, 1, 10, 0, new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc), []);
        var linkedItem = item with { CatalogFoodSeedCode = CarrotSeedCode };
        var date = new DateOnly(2026, 12, 22);

        // A food without a link keeps the JSON, and so the request id, it had before the link existed.
        Assert.DoesNotContain("CatalogFoodSeedCode", JsonSerializer.Serialize(item), StringComparison.Ordinal);
        var unlinked = CloudNutritionDailyLogStore.PrepareBatchSave(date, [item]);
        Assert.Equal(unlinked.RequestId, CloudNutritionDailyLogStore.PrepareBatchSave(date, [item]).RequestId);

        // A linked food sends the link, so its request is a different command, and a retry of it keeps its id.
        Assert.Contains("CatalogFoodSeedCode", JsonSerializer.Serialize(linkedItem), StringComparison.Ordinal);
        var linked = CloudNutritionDailyLogStore.PrepareBatchSave(date, [linkedItem]);
        Assert.NotEqual(unlinked.RequestId, linked.RequestId);
        Assert.Equal(linked.RequestId, CloudNutritionDailyLogStore.PrepareBatchSave(date, [linkedItem]).RequestId);
        Assert.Equal(CarrotSeedCode, Assert.Single(linked.Entries).CatalogFoodSeedCode);
    }

    private static string Sha256(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    // The test source sits inside the repository, so its path finds the root even when the test binaries are built
    // into an artifacts folder outside it. The binary location is only a fallback.
    private static string FindRepoRoot([CallerFilePath] string sourceFile = "")
    {
        foreach (var start in new[] { Path.GetDirectoryName(sourceFile), AppContext.BaseDirectory })
        {
            var directory = start is null ? null : new DirectoryInfo(start);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "src", "MuscleCuties.UI", "MuscleCuties.UI.csproj")))
                    return directory.FullName;
                directory = directory.Parent;
            }
        }
        throw new InvalidOperationException("Repository root was not found.");
    }
}
