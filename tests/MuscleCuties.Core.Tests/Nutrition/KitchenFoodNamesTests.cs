using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.Core.Domain.Nutrition.Planning;

namespace MuscleCuties.Core.Tests.Nutrition;

/// <summary>Every catalog food has a short name a cook would use, in both languages, and search knows it.</summary>
public sealed class KitchenFoodNamesTests
{
    [Fact]
    public void EveryCatalogFoodHasAKitchenNameInBothLanguagesAndNoNameIsLeftOver()
    {
        var foods = MealPlanCatalog.EmbeddedFoods.Select(food => food.Slug).ToHashSet(StringComparer.Ordinal);

        Assert.Empty(foods.Where(slug => KitchenFoodNames.Find(slug) is null));
        Assert.Empty(KitchenFoodNames.All.Where(name => !foods.Contains(name.Slug)));
        Assert.All(KitchenFoodNames.All, name =>
        {
            Assert.False(string.IsNullOrWhiteSpace(name.Name), name.Slug);
            Assert.Contains(name.NameRu, letter => letter is >= 'А' and <= 'я');
            Assert.DoesNotContain(name.Name, letter => letter is '(' or >= 'А' and <= 'я');
        });
    }

    [Fact]
    public void AKitchenNameBelongsToOneFood()
    {
        Assert.Equal(KitchenFoodNames.All.Count, KitchenFoodNames.All.Select(name => name.Name.ToUpperInvariant()).Distinct().Count());
        Assert.Equal(KitchenFoodNames.All.Count, KitchenFoodNames.All.Select(name => name.NameRu.ToUpperInvariant()).Distinct().Count());

        // A kitchen name that is another food's full name would show the wrong grams and picture.
        var owners = MealPlanCatalog.EmbeddedFoods
            .SelectMany(food => new[] { (Name: food.Name, food.Slug), (Name: food.NameRu, food.Slug) })
            .ToLookup(item => item.Name, item => item.Slug, StringComparer.OrdinalIgnoreCase);
        Assert.All(KitchenFoodNames.All, name =>
        {
            Assert.All(owners[name.Name], slug => Assert.Equal(name.Slug, slug));
            Assert.All(owners[name.NameRu], slug => Assert.Equal(name.Slug, slug));
        });
    }

    [Theory]
    [InlineData("rice_white_long_grain_enriched_cooked", "Cooked white rice")]
    [InlineData("potatoes_boiled_flesh_and_skin_without_salt", "Boiled potatoes")]
    [InlineData("shrimp_raw", "Shrimp")]
    public void LabNamesReadLikeAKitchen(string slug, string expected) => Assert.Equal(expected, KitchenFoodNames.Find(slug)!.Name);

    [Theory]
    [InlineData("cooked white rice", "rice_white_long_grain_enriched_cooked")]
    [InlineData("skyr", "yogurt_plain_nonfat_closest_usda_match_for_skyr")]
    [InlineData("скир", "yogurt_plain_nonfat_closest_usda_match_for_skyr")]
    [InlineData("варёный картофель", "potatoes_boiled_flesh_and_skin_without_salt")]
    public void SearchFindsAFoodByItsKitchenName(string query, string slug) =>
        Assert.Equal(slug, CatalogFoodSearch.Search(query, 5)[0].Slug);

    [Fact]
    public void RussianDishTextsUseACooksWords()
    {
        foreach (var recipe in MealPlanCatalog.Embedded.Recipes)
        {
            var text = string.Join("\n", [recipe.NameRu, recipe.DescriptionRu, .. recipe.SpicesRu, .. recipe.StepsRu]);
            // Cumin is зира; тмин is caraway and belongs only to dishes that ask for it.
            if (!recipe.Spices.Contains("caraway")) Assert.DoesNotMatch("(?i)тмин|кумин", text);
            Assert.DoesNotMatch(@"(?i)\bс (?:шпинат|щепот)|\bв взбит|чили хлопь|чили порош|тепло[мй] бурым|эдамамэ|вне огня", text);
            // One spelling: ё wherever the word has it.
            Assert.DoesNotMatch(@"(?i)\b(?:черн(?:ый|ая|ой|ую|ые|ых|ым)|тепл(?:ый|ая|ой|ую|ые|ых|ом)|мед|меда|медом|еще|имбирем|копчен\w*|запечен\w*|тертый|лепешк\w*|зелен(?:ый|ая|ые|ым))\b", text);
        }
    }
}
