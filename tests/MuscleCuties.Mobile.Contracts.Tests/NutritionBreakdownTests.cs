using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.Services.Nutrition;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>"Daily nutrition" lists every value once: eaten against the goal, in numbers a person would say.</summary>
public sealed class NutritionBreakdownTests
{
    private static readonly NutritionMealTarget Goals = new(1850f, 128f, 220f, 51f);

    [Fact]
    public void Every_macro_and_nutrient_is_one_row_with_its_goal()
    {
        var sheet = Show(new NutritionMacros(904f, 60.4f, 110f, 25f, 0f, 0f, 0f),
            Nutrient("Fiber", "g", 12.4f, 25f), Nutrient("Vitamin A", "mcg", 350f, 700f), Nutrient("Vitamin B12", "mcg", 1.23f, 2.4f));

        Assert.Equal(["Nutrition_Macro_Calories", "Nutrition_Macro_Protein", "Nutrition_Macro_Carbs", "Nutrition_Macro_Fat", "Fiber"],
            sheet.MacroRows.Select(row => row.Name));
        Assert.Equal("Nutrition_Format_EatenOfGoal:60,128,Nutrition_Unit_Grams", sheet.MacroRows[1].ValueText);
        Assert.Equal("Nutrition_Format_EatenOfGoal:12,25,Nutrition_Unit_Grams", sheet.MacroRows[4].ValueText);
        // Fiber is no vitamin, and only a goal below ten needs a decimal.
        Assert.Equal(["Vitamin A", "Vitamin B12"], sheet.NutrientRows.Select(row => row.Name));
        Assert.Equal("Nutrition_Format_EatenOfGoal:350,700,Nutrition_Unit_Micrograms", sheet.NutrientRows[0].ValueText);
        Assert.Equal($"Nutrition_Format_EatenOfGoal:{1.2:0.0},{2.4:0.0},Nutrition_Unit_Micrograms", sheet.NutrientRows[1].ValueText);
        Assert.Equal(0.5f, sheet.NutrientRows[0].EatenShare, 0.001f);
        Assert.False(sheet.HasNothingLogged);
        Assert.Equal("Nutrition_Breakdown_TargetsReachedFormat:0,2", sheet.NutrientSummaryText);
        Assert.True(sheet.HasCoverageText);
    }

    [Fact]
    public void An_empty_day_says_so_once_and_keeps_its_goals()
    {
        var sheet = Show(new NutritionMacros(0f, 0f, 0f, 0f, 0f, 0f, 0f), Nutrient("Fiber", "g", 0f, 25f), Nutrient("Zinc", "mg", 0f, 8f));

        Assert.True(sheet.HasNothingLogged);
        Assert.False(sheet.HasCoverageText);
        Assert.Empty(sheet.NutrientSummaryText);
        Assert.Equal("Nutrition_Format_EatenOfGoal:0,8,Nutrition_Unit_Milligrams", sheet.NutrientRows[0].ValueText);
        Assert.All(sheet.MacroRows, row => Assert.True(row.HasGoal));
    }

    [Fact]
    public void A_nutrient_without_a_goal_shows_its_amount_and_no_bar()
    {
        var row = Assert.Single(Show(new NutritionMacros(100f, 5f, 5f, 5f, 0f, 0f, 0f), Nutrient("Potassium", "mg", 410f, 0f)).NutrientRows);

        Assert.False(row.HasGoal);
        Assert.Equal("Nutrition_Format_AmountWithUnit:410,Nutrition_Unit_Milligrams", row.ValueText);
        Assert.Equal($"Potassium: {row.ValueText}", row.AccessibilityText);
    }

    [Fact]
    public void Opening_another_day_never_shows_the_previous_numbers()
    {
        var sheet = Show(new NutritionMacros(100f, 5f, 5f, 5f, 0f, 0f, 0f), Nutrient("Zinc", "mg", 4f, 8f));

        sheet.ShowLoading("next");
        Assert.Empty(sheet.MacroRows);
        Assert.False(sheet.HasNutrientRows);
        sheet.ShowError("next", "offline");
        Assert.True(sheet.HasError);
        Assert.Empty(sheet.MacroRows);
    }

    [Fact]
    public void Full_micronutrient_coverage_says_nothing_and_missing_items_are_named()
    {
        Assert.Empty(NutritionBreakdownPresenter.DescribeCoverage(new MicronutrientCoverage("Complete", 3, 0, [])));
        Assert.Equal("Nutrition_Breakdown_CoverageNames:Oats", NutritionBreakdownPresenter.DescribeCoverage(
            new MicronutrientCoverage("Complete", 3, 0, ["Oats"])));
    }

    private static NutritionBreakdownPresenter Show(NutritionMacros macros, params DailyMicronutrientItem[] nutrients)
    {
        var sheet = new NutritionBreakdownPresenter();
        sheet.Show("day", macros, Goals, nutrients, null, "coverage");
        return sheet;
    }

    private static DailyMicronutrientItem Nutrient(string name, string unit, float amount, float goal) =>
        new() { Name = name, Unit = unit, Amount = amount, Goal = goal };
}
