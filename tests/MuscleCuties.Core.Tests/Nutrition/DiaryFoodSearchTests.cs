using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Core.Models.Nutrition.Planning;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;

namespace MuscleCuties.Core.Tests.Nutrition;

/// <summary>Food search over the shipped catalog: both languages, ranking, spelling tolerance and her own foods first.</summary>
public sealed class DiaryFoodSearchTests
{
    private static string[] Names(string query, int maximum = 50) =>
        CatalogFoodSearch.Search(query, maximum).Select(food => food.Name).ToArray();

    [Fact]
    public void Chick_finds_chicken_and_chickpeas_for_a_person_who_logged_nothing()
    {
        var results = DiaryFoodSearch.Search("chick", [], russian: false);

        Assert.Empty(results.Logged);
        Assert.Contains(results.Catalog, food => food.Name == "Raw chicken breast");
        Assert.Contains(results.Catalog, food => food.Name == "Cooked chickpeas");
    }

    [Theory]
    [InlineData("кур")]
    [InlineData("КУР")]
    [InlineData("  кур ")]
    [InlineData("курица")]
    public void Russian_text_finds_chicken(string query) => Assert.Contains("Chicken breast, raw", Names(query));

    [Theory]
    [InlineData("мёд")]
    [InlineData("мед")]
    [InlineData("МЁД")]
    [InlineData("honey")]
    public void Yo_ye_and_case_do_not_matter(string query) => Assert.Equal("Honey", Names(query)[0]);

    [Fact]
    public void A_word_is_not_found_across_the_start_of_another_word()
    {
        Assert.DoesNotContain(Names("oats"), name => name.Contains("groats", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(Names("oats"), name => name.Contains("oats", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(Names("berries"), name => name.Contains("Blueberries", StringComparison.OrdinalIgnoreCase));
        var groats = new FoodCatalogCandidate(1, "Buckwheat groats", 340, 13, 72, 3, false, null, "SR", null, null, null, null,
            null, null, null);
        Assert.Empty(FoodCatalogRankingRule.Rank("oats", [groats]));
        Assert.Single(FoodCatalogRankingRule.Rank("wheat", [groats]));
    }

    [Fact]
    public void Unset_fibre_follows_the_calculated_target_and_her_own_wins()
    {
        var fibre = Array.IndexOf(PlanNutrientGoals.Tracked, PlanNutrient.Fiber);

        Assert.Equal(29f, PlanNutrientGoals.Resolve(null, ProfileNutritionTargetsRule.FiberTarget(2070f, CyclePhase.Follicular))[fibre]);
        Assert.Equal(35f, PlanNutrientGoals.Resolve(ProfileNutritionGoals.Empty with { Fiber = 35f }, 29f)[fibre]);
        Assert.Equal(25f, PlanNutrientGoals.Resolve(null)[fibre]);
    }

    [Fact]
    public void Prefix_matches_come_before_word_and_middle_matches()
    {
        var names = Names("chick");
        var lastPrefix = Array.FindLastIndex(names, name => name.StartsWith("Chick", StringComparison.Ordinal));
        Assert.True(lastPrefix < Array.IndexOf(names, "Ground chicken, raw"));

        // "pea" starts "Pears" and "Peanut butter" and stands inside "Chickpeas".
        names = Names("pea");
        Assert.True(Array.IndexOf(names, "Pears, raw") < Array.IndexOf(names, "Split peas, green, mature seeds, cooked, boiled"));
        Assert.True(Array.IndexOf(names, "Split peas, green, mature seeds, cooked, boiled") < Array.IndexOf(names, "Chickpeas, cooked"));
    }

    /// <summary>"сыр" is also the beginning of "сырая", so raw broccoli used to stand above cheese.</summary>
    [Fact]
    public void A_whole_word_comes_before_a_longer_word_that_only_begins_with_it()
    {
        var found = CatalogFoodSearch.Search("сыр", 50).ToList();
        var lastCheese = found.FindLastIndex(food => CatalogFoodSearch.Fold(food.NameRu).Split(' ').Contains("сыр"));
        var firstRaw = found.FindIndex(food => food.Slug.Contains("broccoli", StringComparison.Ordinal));

        Assert.True(lastCheese >= 0);
        Assert.True(firstRaw > lastCheese);
    }

    [Fact]
    public void Plural_finds_the_singular_without_unrelated_words()
    {
        Assert.Contains("Egg, white, raw, fresh", Names("eggs"));
        Assert.DoesNotContain("Peanut butter, natural", Names("peas"));
    }

    [Theory]
    [InlineData("chicken raw", "Chicken breast, raw")]
    [InlineData("грудка кур", "Chicken breast, raw")]
    public void Every_word_must_match_in_any_order(string query, string expected)
    {
        Assert.Contains(expected, Names(query));
        Assert.DoesNotContain("Honey", Names(query));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("c")]
    [InlineData(" к ")]
    [InlineData("zzzz")]
    [InlineData(",,,")]
    public void Too_short_or_unknown_text_returns_nothing(string? query) => Assert.Empty(CatalogFoodSearch.Search(query, 10));

    [Fact]
    public void Her_own_foods_come_first_and_a_linked_one_matches_in_the_other_language()
    {
        var breast = CatalogFoodSearch.Search("chicken breast, raw", 1)[0];
        QuickFoodItemSnapshot[] logged =
        [
            Logged("Grandma soup"),
            Logged("Home chicken soup"),
            Logged("Chicken breast, raw") with { CatalogFoodSeedCode = breast.SeedCode, ServingSize = 150 }
        ];

        var english = DiaryFoodSearch.Search("chick", logged, russian: false);
        Assert.Equal(["Chicken breast, raw", "Home chicken soup"], english.Logged.Select(food => food.Name));
        Assert.Equal(150, english.All.First().ServingSize);

        var russian = DiaryFoodSearch.Search("кур", logged, russian: true);
        Assert.Equal("Chicken breast, raw", Assert.Single(russian.Logged).Name);
        Assert.Contains(russian.Catalog, food => food.Name == "Сырая куриная грудка");
    }

    [Fact]
    public void A_catalog_result_is_100_grams_and_keeps_its_seed_code()
    {
        var food = DiaryFoodSearch.Search("honey", [], russian: false).Catalog[0];
        var source = CatalogFoodSearch.Find(food.CatalogFoodSeedCode);

        Assert.NotNull(source);
        Assert.Equal((100d, "g", 1d), (food.ServingSize, food.ServingUnit, food.ServingsCount));
        Assert.Equal(Math.Round((double)source.Per100g[0]!.Value, 1), food.Calories);
        Assert.StartsWith("urn:musclecuties:seed:", food.CatalogFoodSeedCode, StringComparison.Ordinal);
    }

    [Fact]
    public void Server_ranking_matches_the_russian_name_and_folds_yo()
    {
        var honey = Candidate(1, "Honey", "Мёд");
        var chicken = Candidate(2, "Chicken breast, raw", "Куриная грудка, сырая");

        Assert.Equal("Honey", Assert.Single(FoodCatalogRankingRule.Rank("мед", [honey, chicken])).Name);
        Assert.Equal("Honey", Assert.Single(FoodCatalogRankingRule.Rank("МЁД", [honey, chicken])).Name);
        Assert.Equal("Chicken breast, raw", Assert.Single(FoodCatalogRankingRule.Rank("кур", [honey, chicken])).Name);
        Assert.Equal("Honey", Assert.Single(FoodCatalogRankingRule.Rank("honey", [honey, chicken])).Name);
    }

    private static QuickFoodItemSnapshot Logged(string name) => new(name, 200, "g", 1, 100, 5, 5, 5, string.Empty);

    private static FoodCatalogCandidate Candidate(int id, string name, string nameRu) => new(id, name, 100, 10, 10, 1, false,
        id, "Foundation", null, null, null, null, 100, "g", null, NameRu: nameRu);
}
