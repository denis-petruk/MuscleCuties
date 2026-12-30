using MuscleCuties.UI.ViewModels.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.Recipes;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>The optional cooked-weight field stays behind one quiet row until it is opened or has a value.</summary>
public sealed class RecipeBuilderOptionalFieldTests
{
    [Fact]
    public void Cooked_weight_is_hidden_until_she_opens_it()
    {
        using var vm = new FoodLogViewModel(null!, new RecipePortionUseCase(), new WaterQuickAddDefaults([250]));

        Assert.False(vm.IsCookedWeightOpen);

        vm.OpenCookedWeightCommand.Execute(null);

        Assert.True(vm.IsCookedWeightOpen);
    }

    [Fact]
    public void Typing_a_cooked_weight_keeps_the_field_open()
    {
        using var vm = new FoodLogViewModel(null!, new RecipePortionUseCase(), new WaterQuickAddDefaults([250]));

        vm.RecipeCookedWeightText = "420";

        Assert.True(vm.IsCookedWeightOpen);
    }
}
