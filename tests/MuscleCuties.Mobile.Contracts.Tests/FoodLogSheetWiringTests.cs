using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>Guards the add-food sheet's layout and the order in which the page opens it.</summary>
public sealed class FoodLogSheetWiringTests
{
    private const string Page = "Pages/Nutrition/FoodLogPage.xaml";
    private const string Sheet = "Controls/Nutrition/FoodLogEntrySheet.xaml";

    [Fact]
    public void The_sheet_and_its_backdrop_cover_every_row_of_the_page()
    {
        Assert.Contains("x:Name=\"EntrySheet\"\n            x:TypeArguments=\"nutritionControls:FoodLogEntrySheet\"\n            Grid.RowSpan=\"3\"",
            Read(Page), StringComparison.Ordinal);
        Assert.Single(Regex.Matches(Read(Sheet), "ModalBackdrop"));
    }

    [Fact]
    public void Search_comes_first_then_scan_and_by_hand_then_more_then_the_foods()
    {
        var page = Read(Sheet);
        string[] order =
        [
            "x:Name=\"EditFoodSearchEntry\"", "{Binding OpenBarcodeScannerCommand}", "x:Name=\"FoodSearchVoiceButton\"",
            "{Binding ToggleMoreWaysCommand}", "{Binding ShowsMoreWays}", "{Binding UseManualFoodCommand}",
            "{Binding OpenQuickAddCaloriesCommand}", "{Binding OpenRecipeBuilderCommand}", "{Binding FoodSearchResults}",
            "{Binding ShowsRecentIngredients}", "{Binding ShowsRecentSuggestions}", "{Binding ShowsCommonFoods}"
        ];
        var positions = order.Select(part => page.IndexOf(part, StringComparison.Ordinal)).ToArray();
        Assert.DoesNotContain(-1, positions);
        Assert.Equal(positions.Order(), positions);
    }

    [Fact]
    public void Empty_sections_are_hidden_without_explaining_the_rules_or_spinning()
    {
        var page = Read(Sheet);
        Assert.DoesNotContain("NoEligibleAcceptedSuggestions", page, StringComparison.Ordinal);
        Assert.DoesNotContain("NothingLoggedInThisMeal", page, StringComparison.Ordinal);
        Assert.DoesNotContain("IsLoadingFastLogging", page, StringComparison.Ordinal);
        Assert.DoesNotContain("IsRunning=\"{Binding IsSearchingFood}\"", page, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("FoodLogRecipeBuilderView")]
    [InlineData("FoodLogQuickCaloriesView")]
    [InlineData("FoodLogBarcodeView")]
    [InlineData("FoodLogManualEditorView")]
    public void A_form_that_is_not_needed_to_open_the_sheet_is_built_on_first_use(string view) =>
        Assert.Contains($"x:TypeArguments=\"nutritionControls:{view}\"", Read(Sheet), StringComparison.Ordinal);

    [Fact]
    public void The_page_builds_only_what_its_first_frame_shows()
    {
        var page = Read(Page);
        Assert.DoesNotContain("AnimatedModalView", page, StringComparison.Ordinal);
        foreach (var later in new[] { "FoodLogEntrySheet", "NutritionBreakdownModal", "FoodLogDayExtrasView" })
            Assert.Contains($"x:TypeArguments=\"nutritionControls:{later}\"", page, StringComparison.Ordinal);
        Assert.Contains("HydrationLogView", Read("Controls/Nutrition/FoodLogDayExtrasView.xaml"), StringComparison.Ordinal);
        // One week row for the text size in use; the other stays without cells.
        Assert.DoesNotContain("{Binding DateStripDays}", page, StringComparison.Ordinal);
    }

    [Fact]
    public void The_meals_follow_one_compact_day_card_and_the_header_has_the_one_add_action()
    {
        var page = Read(Page);
        Assert.DoesNotContain("AdaptiveKittenArt", page, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(page, "FormattedSelectedDate"));
        Assert.Single(Regex.Matches(page, "OpenBreakdownCommand"));
        Assert.Single(Regex.Matches(page, "OpenAddFoodCommand"));
        Assert.True(page.IndexOf("OpenAddFoodCommand", StringComparison.Ordinal) < page.IndexOf("<CollectionView", StringComparison.Ordinal));
        // Under the list there is only a short confirmation, so no bar doubles the tab bar.
        var after = page[page.IndexOf("</CollectionView>", StringComparison.Ordinal)..];
        // The confirmation itself holds the only button: Undo.
        Assert.Single(Regex.Matches(after, "<Button "));
        Assert.Contains("{Binding UndoLoggedFoodCommand}", after, StringComparison.Ordinal);
    }

    [Fact]
    public void A_diary_row_only_opens_and_the_template_is_saved_from_the_edit_sheet()
    {
        var row = Read("Controls/Nutrition/MealCardView.xaml");
        Assert.Single(Regex.Matches(row, "<TapGestureRecognizer"));
        Assert.DoesNotContain("<Button", row, StringComparison.Ordinal);
        Assert.DoesNotContain("MealEditAction", row, StringComparison.Ordinal);
        Assert.Contains("RowChevron", row, StringComparison.Ordinal);
        Assert.Contains("{Binding SaveEditedMealAsTemplateCommand}", Read("Controls/Nutrition/FoodLogManualEditorView.xaml"), StringComparison.Ordinal);
    }

    [Fact]
    public void Every_list_of_the_sheet_has_the_same_rows_with_one_tap_add_and_ticks()
    {
        var sheet = Read(Sheet);
        Assert.DoesNotContain("Columns=\"2\"", sheet, StringComparison.Ordinal);
        Assert.Equal(4, Regex.Matches(sheet, "<nutritionControls:QuickFoodItemRow").Count);
        var row = Read("Controls/Nutrition/QuickFoodItemRow.xaml");
        foreach (var part in new[] { "IsSelected", "QuickLogFoodCommand", "SelectQuickFoodCommand" })
            Assert.Contains(part, row, StringComparison.Ordinal);
    }

    [Fact]
    public void Nutrition_and_the_diary_open_the_same_sheet_which_closes_with_an_x()
    {
        const string host = "x:TypeArguments=\"nutritionControls:FoodLogEntrySheet\"";
        foreach (var page in new[] { Page, "Pages/Nutrition/NutritionPage.xaml" })
        {
            Assert.Contains(host, Read(page), StringComparison.Ordinal);
            Assert.Contains("Dictation = _dictation;", Read(page + ".cs"), StringComparison.Ordinal);
        }

        var sheet = Read(Sheet);
        Assert.Contains("ModalCloseIcon", sheet, StringComparison.Ordinal);
        Assert.DoesNotContain("Common_Cancel", sheet, StringComparison.Ordinal);
        // The keyboard must not cover the foods when the sheet opens.
        Assert.Contains("AutoFocusFirstControl=\"False\"", sheet, StringComparison.Ordinal);
        Assert.False(File.Exists(PathOf("Controls/Nutrition/MealEntryModal.xaml")));
        Assert.False(File.Exists(PathOf("Controls/Nutrition/MealReceiptSheet.xaml")));
    }

    [Fact]
    public void Without_a_camera_the_barcode_form_offers_no_camera_action() =>
        Assert.Contains("IsVisible=\"{Binding HasCamera}\"", Read("Controls/Nutrition/FoodLogBarcodeView.xaml"), StringComparison.Ordinal);

    [Fact]
    public void The_requested_sheet_opens_with_the_page_and_not_after_the_day_has_loaded()
    {
        var code = Read(Page + ".cs");
        var query = code.IndexOf("void ApplyQueryAttributes", StringComparison.Ordinal);
        var opened = code.IndexOf("OpenPendingAddFood();", query, StringComparison.Ordinal);
        var loaded = code.IndexOf("InitializeAsync()", query, StringComparison.Ordinal);
        Assert.InRange(opened, query, loaded);
    }

    private static string Read(string path) =>
        File.ReadAllText(PathOf(path)).Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string PathOf(string path, [CallerFilePath] string testFile = "") =>
        Path.Combine(Path.GetDirectoryName(testFile)!, "..", "..", "src", "MuscleCuties.UI", path);
}
