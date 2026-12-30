using MuscleCuties.Core.Domain.Nutrition;
using Xunit;

namespace MuscleCuties.Core.Tests.Nutrition;

public sealed class SharedFoodSearchRuleTests
{
    private static readonly SharedFoodMatch PlainYogurt = Generic("fdc:1", "Yogurt, plain", "Йогурт натуральный", 1);
    private static readonly SharedFoodMatch ChobaniYogurt = Product("off:1", "Greek yogurt vanilla", "Chobani", 900);
    private static readonly SharedFoodMatch OtherYogurt = Product("off:2", "Yogurt", "Oikos", 10);

    [Fact]
    public void A_plain_food_comes_before_brands_unless_the_query_names_the_brand()
    {
        Assert.Equal(["fdc:1", "off:2", "off:1"], Codes("yogurt", OtherYogurt, ChobaniYogurt, PlainYogurt));
        Assert.Equal("off:1", Codes("chobani yogurt", OtherYogurt, ChobaniYogurt)[0]);
    }

    [Fact]
    public void Equal_matches_are_ordered_by_popularity()
    {
        var rare = Product("off:3", "Vanilla yogurt", "Chobani", 1);
        Assert.Equal(["off:1", "off:3"], Codes("chobani", rare, ChobaniYogurt));
    }

    [Fact]
    public void One_product_in_several_package_sizes_is_listed_once()
    {
        var bigger = Product("off:4", "Greek Yogurt Vanilla", "CHOBANI", 5);
        Assert.Equal(["off:1"], Codes("chobani", bigger, ChobaniYogurt));
    }

    [Fact]
    public void A_russian_query_shows_the_russian_name_and_an_english_one_the_english()
    {
        Assert.Equal("Йогурт натуральный", Assert.Single(SharedFoodSearchRule.Rank("йогурт", [PlainYogurt], 50)).Name);
        Assert.Equal("Yogurt, plain", Assert.Single(SharedFoodSearchRule.Rank("yogurt", [PlainYogurt], 50)).Name);
    }

    [Fact]
    public void The_brand_is_shown_when_the_name_does_not_say_it()
    {
        Assert.Equal("Greek yogurt vanilla, Chobani", SharedFoodSearchRule.Rank("chobani", [ChobaniYogurt], 50)[0].Name);
        var named = Product("off:5", "Chobani Flip", "Chobani", 1);
        Assert.Equal("Chobani Flip", SharedFoodSearchRule.Rank("chobani", [named], 50)[0].Name);
    }

    [Fact]
    public void A_mistyped_plain_food_comes_before_a_product_spelled_like_the_mistake()
    {
        var banana = Generic("fdc:3", "Bananas, raw", "Банан, сырой", 1);
        var pepper = Generic("fdc:4", "Pepper, banana, raw", "Перец банановый", 90);
        Assert.Equal(["fdc:3", "fdc:4", "off:7"], Codes("bananna", Product("off:7", "Bananna Peppers", "Roseli", 9), pepper, banana));
    }

    [Fact]
    public void Everyday_words_and_brands_in_the_other_alphabet_find_the_same_foods()
    {
        var potato = Generic("fdc:2", "Potato, raw", "Картофель, сырой", 1);
        var candy = Product("off:6", "Картошка пирожное", "Acme", 900);
        Assert.Equal(["fdc:2", "off:6"], Codes("картошка", candy, potato));
        Assert.Equal(["off:1", "off:2"], Codes("чобани", OtherYogurt, ChobaniYogurt));
        Assert.Equal(["картошк", "картофел"], SharedFoodSearchRule.Spellings("картошку"));
    }

    [Theory]
    [InlineData("chobanni", true)]
    [InlineData("йогрут", true)]
    [InlineData("chobani yogrt", true)]
    [InlineData("yoga", false)]
    [InlineData("qwerty", false)]
    public void Only_a_near_spelling_counts_as_a_typo(string query, bool expected) =>
        Assert.Equal(expected, SharedFoodSearchRule.IsLikelyTypo(query,
            ChobaniYogurt.Food with { NameRu = "Йогурт ванильный" }));

    [Theory]
    [InlineData("Liberté", "liberte")]
    [InlineData("МЁД", "мед")]
    [InlineData("груша", "груш")]
    [InlineData("сыр", "сыр")]
    [InlineData("berries", "berr")]
    public void Words_are_folded_and_cut_to_what_their_forms_share(string query, string expected) =>
        Assert.Equal(expected, SharedFoodSearchRule.Stem(Assert.Single(SharedFoodSearchRule.Words(query))));

    private static string?[] Codes(string query, params SharedFoodMatch[] matches) =>
        SharedFoodSearchRule.Rank(query, matches, 50).Select(food => food.SeedCode).ToArray();

    private static SharedFoodMatch Generic(string code, string name, string nameRu, int popularity) =>
        new(Food(code, name, null) with { NameRu = nameRu }, true, popularity);

    private static SharedFoodMatch Product(string code, string name, string brand, int popularity) =>
        new(Food(code, name, brand), false, popularity);

    private static FoodCatalogCandidate Food(string code, string name, string? brand) =>
        new(0, name, 60, 5, 7, 1, false, null, null, brand, null, null, null, null, null, null, SeedCode: code);
}
