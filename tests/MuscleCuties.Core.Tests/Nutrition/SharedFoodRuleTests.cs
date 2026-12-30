using MuscleCuties.Core.Domain.Nutrition;
using Xunit;

namespace MuscleCuties.Core.Tests.Nutrition;

/// <summary>What may leave a person's own list and be shown to everyone.</summary>
public sealed class SharedFoodRuleTests
{
    [Theory]
    [InlineData("Творог 5%", "Простоквашино", 121, 16, 3, 5)]
    [InlineData("Dr.Oetker pizza 320 g", null, 240, 10, 28, 9)]
    [InlineData("7UP 330 ml 🥤", "St. Dalfour", 42, 0, 10.4, 0)]
    [InlineData("Olive oil", null, 884, 0, 0, 100)]
    [InlineData("Огурец", null, 15, 0.7, 3.6, 0.1)]
    public void Ordinary_food_may_be_shared(string name, string? brand, double kcal, double protein, double carbs, double fats) =>
        Assert.Null(SharedFoodRule.Refusal(name, brand, kcal, protein, carbs, fats));

    [Theory]
    [InlineData("Yogurt https://shop.example")]
    [InlineData("Yogurt www.shop")]
    [InlineData("Йогурт магазин.рф")]
    [InlineData("Yogurt anna@mail")]
    [InlineData("Yogurt +7 (701) 234-56-78")]
    [InlineData("Yogurt ７０１２３４５６７")]
    [InlineData("Yogurt 2-34-56-78")]
    [InlineData("Yogurt 701–234/56_78")]
    [InlineData("Yog\u200Burt")]
    [InlineData("12345")]
    public void Contacts_and_hidden_text_stay_private(string text)
    {
        Assert.Equal(SharedFoodRule.TextRefusal, SharedFoodRule.Refusal(text, null, 60, 4, 6, 2));
        Assert.Equal(SharedFoodRule.TextRefusal, SharedFoodRule.Refusal("Yogurt", text, 60, 4, 6, 2));
    }

    [Theory]
    [InlineData(600, 4, 6, 2)]
    [InlineData(60, 40, 60, 20)]
    [InlineData(1000, 0, 0, 111)]
    [InlineData(450, 50, 60, 1)]
    public void Numbers_that_do_not_fit_stay_private(double kcal, double protein, double carbs, double fats) =>
        Assert.Equal(SharedFoodRule.NumbersRefusal, SharedFoodRule.Refusal("Yogurt", null, kcal, protein, carbs, fats));

    [Theory]
    [InlineData("4870000000012", 4870000000012L)]
    [InlineData("099000000004", 99000000004L)]
    [InlineData("2000000000008", null)]
    [InlineData("200000000004", null)]
    [InlineData("400000000008", null)]
    [InlineData("20000004", null)]
    [InlineData("123456", null)]
    [InlineData("CARD-1", null)]
    public void Only_numbers_every_shop_uses_are_public(string code, long? expected) =>
        Assert.Equal(expected, SharedFoodRule.PublicProductNumber(Barcode.Create(code)));
}
