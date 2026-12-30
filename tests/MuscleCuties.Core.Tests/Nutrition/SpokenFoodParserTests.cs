using System.Globalization;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;
using Xunit;

namespace MuscleCuties.Core.Tests.Nutrition;

/// <summary>A spoken phrase becomes foods with amounts, in both languages. Expected form: "query|amount|unit" per food.</summary>
public sealed class SpokenFoodParserTests
{
    [Theory]
    [InlineData("Two eggs and toast", "eggs|2|Count; toast||Count")]
    [InlineData("I had 200 grams of chicken, a cup of rice and a banana for breakfast", "chicken|200|Gram; rice|1|Cup; banana|1|Count")]
    [InlineData("chicken 200 grams rice 150 grams", "chicken|200|Gram; rice|150|Gram")]
    [InlineData("one hundred and fifty grams of salmon", "salmon|150|Gram")]
    [InlineData("two and a half cups of milk", "milk|2.5|Cup")]
    [InlineData("half an avocado", "avocado|0.5|Count")]
    [InlineData("2% milk", "milk||Count")]
    [InlineData("1,200 grams of potatoes", "potatoes|1200|Gram")]
    [InlineData("1,5 kg potatoes", "potatoes|1500|Gram")]
    [InlineData("0,250 kg rice", "rice|250|Gram")]
    [InlineData("1,200 кг картошки", "картошки|1200|Gram")]
    [InlineData("1.5 kg potatoes", "potatoes|1500|Gram")]
    [InlineData("200g yogurt with honey", "yogurt|200|Gram; honey||Count")]
    [InlineData("a bowl of oatmeal", "oatmeal|vague|Count")]
    [InlineData("two slices of bread and a tablespoon of peanut butter", "bread|2|Slice; peanut butter|1|Tablespoon")]
    [InlineData("a dozen shrimp", "shrimp|12|Count")]
    [InlineData("a couple of eggs", "eggs|2|Count")]
    [InlineData("greek yogurt", "greek yogurt||Count")]
    [InlineData("I ate today", "")]
    [InlineData("Два яйца и тост", "яйца|2|Count; тост||Count")]
    [InlineData("Двести пятьдесят грамм курицы и стакан молока", "курицы|250|Gram; молока|1|Cup")]
    [InlineData("я съела на завтрак овсянку с бананом", "овсянку||Count; бананом||Count")]
    [InlineData("курица 200 грамм, рис 150 г", "курица|200|Gram; рис|150|Gram")]
    [InlineData("полтора стакана кефира", "кефира|1.5|Cup")]
    [InlineData("два с половиной стакана молока", "молока|2.5|Cup")]
    [InlineData("столовая ложка мёда и чайная ложка масла", "мёда|1|Tablespoon; масла|1|Teaspoon")]
    [InlineData("пол авокадо", "авокадо|0.5|Count")]
    [InlineData("тарелка супа", "супа|vague|Count")]
    [InlineData("300 мл молока 2,5%", "молока|300|Millilitre")]
    public void A_phrase_becomes_foods_with_amounts(string phrase, string expected) =>
        Assert.Equal(expected, string.Join("; ", SpokenFoodParser.Parse(phrase).Select(food => string.Create(
            CultureInfo.InvariantCulture, $"{food.Query}|{(food.HasVagueAmount ? "vague" : food.Amount?.ToString(CultureInfo.InvariantCulture))}|{food.Unit}"))));

    [Fact]
    public void Silence_has_no_foods()
    {
        Assert.Empty(SpokenFoodParser.Parse(null));
        Assert.Empty(SpokenFoodParser.Parse(" . "));
    }
}
