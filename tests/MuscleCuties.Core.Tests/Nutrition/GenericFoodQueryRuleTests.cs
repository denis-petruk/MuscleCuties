using MuscleCuties.Core.Domain.Nutrition;
using Xunit;

namespace MuscleCuties.Core.Tests.Nutrition;

/// <summary>Only plain food words may leave for the outside catalog.</summary>
public sealed class GenericFoodQueryRuleTests
{
    [Theory]
    [InlineData("Persimmon", "persimmon")]
    [InlineData("grilled halibut", "grilled halibut")]
    [InlineData("Cranberries, dried", "cranberries dried")]
    [InlineData("grandma's pie", "")]
    [InlineData("Anna persimmon", "")]
    [InlineData("persimmon 1990", "")]
    [InlineData("diabetes bread", "")]
    [InlineData("grilled", "")]
    public void Plain_foods_pass_and_anything_else_stays(string typed, string sent) =>
        Assert.Equal(sent, GenericFoodQueryRule.NormalizeOrEmpty(typed));
}
