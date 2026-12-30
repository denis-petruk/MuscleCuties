using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.ViewModels.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.Recipes;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>The water sheet's amount row: her saved amounts when she has any, otherwise the suggested volumes.</summary>
public sealed class WaterSheetTests
{
    [Fact]
    public void The_amount_row_offers_the_suggested_volumes_until_she_saves_her_own()
    {
        using var vm = new FoodLogViewModel(null!, new RecipePortionUseCase(), new WaterQuickAddDefaults([250, 500]));

        Assert.Equal([250, 500], vm.WaterAmountChips.Select(chip => chip.Millilitres));
        Assert.Equal("Nutrition_Hydration_ChipFormat:250", vm.WaterAmountChips[0].Label);
    }

    [Fact]
    public void Her_saved_amounts_replace_the_suggested_row_in_their_own_order()
    {
        using var vm = new FoodLogViewModel(null!, new RecipePortionUseCase(), new WaterQuickAddDefaults([250, 500]));

        vm.HydrationPresets = [new HydrationPreset(Guid.NewGuid(), "Glass", 330), new HydrationPreset(Guid.NewGuid(), "Bottle", 750)];

        Assert.Equal([330, 750], vm.WaterAmountChips.Select(chip => chip.Millilitres));
    }

    [Fact]
    public void The_amount_row_has_one_column_per_amount_up_to_four()
    {
        using var two = new FoodLogViewModel(null!, new RecipePortionUseCase(), new WaterQuickAddDefaults([250, 500]));
        using var five = new FoodLogViewModel(null!, new RecipePortionUseCase(), new WaterQuickAddDefaults([100, 250, 500, 750, 1000]));

        Assert.Equal(2, two.WaterChipColumns);
        Assert.Equal(4, five.WaterChipColumns);
    }

    [Fact]
    public void An_entry_line_is_just_its_amount()
    {
        Assert.Equal("Nutrition_Hydration_EntryAmount:250", new HydrationEntry(Guid.NewGuid(), 250, 1).DisplayText);
    }

    [Fact]
    public void The_amount_row_is_an_adaptive_row_whose_buttons_fill_their_cell()
    {
        var sheet = System.Xml.Linq.XDocument.Load(Path.Combine(UiRoot(), "Controls", "Nutrition", "HydrationSheetModal.xaml")).Root!;
        var row = sheet.Descendants().Single(item => item.Name.LocalName == "AdaptiveRow");
        Assert.Equal("{Binding WaterChipColumns}", (string?)row.Attribute("Columns"));
        var chip = sheet.Descendants().Single(item => item.Name.LocalName == "DataTemplate"
            && (string?)item.Attribute("{http://schemas.microsoft.com/winfx/2009/xaml}Key") == "WaterAmountChipTemplate");
        Assert.Equal("Fill", (string?)chip.Descendants().Single(item => item.Name.LocalName == "Button").Attribute("HorizontalOptions"));
    }

    private static string UiRoot([System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "src", "MuscleCuties.UI"));
}
