using System.Xml.Linq;

namespace MuscleCuties.Core.Tests.Nutrition;

/// <summary>The day menu once existed without a single control that opened it. These tests read the page's XAML and fail
/// when the menu, its recipe or its logging cannot be reached from the Nutrition tab again.</summary>
public sealed class DayMenuReachabilityTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2009/xaml";
    private static readonly string UiRoot = Path.Combine(FindRepositoryRoot(), "src", "MuscleCuties.UI");

    [Fact]
    public void TheMenuStandsOnTheNutritionPageAboveTheMealsWithoutATap()
    {
        var scroll = Load("Pages", "Nutrition", "NutritionPage.xaml")
            .Descendants().Single(element => element.Name.LocalName == "ScrollView");
        var column = scroll.Elements().Single().Elements().ToList();

        var menu = column.FindIndex(element => element.Name.LocalName == "DayMenuSection");
        Assert.Equal(1, menu);
        // The first card is the calorie ring; nothing may hide the menu that follows it.
        Assert.Contains(column[0].DescendantsAndSelf(), element => element.Name.LocalName == "DashboardProgressRing");
        Assert.Null(column[menu].Attribute("IsVisible"));
    }

    [Fact]
    public void TheMenuBindsItsRowsItsRecipeItsCheckAndTheWholeDay()
    {
        var section = Load("Controls", "Nutrition", "DayMenuSection.xaml");

        Assert.Contains(section.Descendants(), element => Attribute(element, "BindableLayout.ItemsSource") == "{Binding DayMenuRows}");
        Assert.Contains(section.Descendants(), element =>
            element.Name.LocalName == "Button" && Attribute(element, "Command") == "{Binding StartDayPlanCommand}");
        var row = section.Descendants().Single(element => element.Name.LocalName == "DayMenuRowView");
        Assert.StartsWith("{Binding OpenDayMenuRowCommand,", Attribute(row, "OpenCommand"));
        Assert.StartsWith("{Binding ToggleDayMenuRowCommand,", Attribute(row, "CheckCommand"));
    }

    [Fact]
    public void TheWholeDayOpensItsOwnSheetWithMacrosAndEveryNutrient()
    {
        Assert.Contains(Load("Pages", "Nutrition", "NutritionPage.xaml").Descendants(), element =>
            element.Name.LocalName == "LazyView" && Attribute(element, "IsVisible") == "{Binding IsDaySheetVisible}");
        var sheet = Load("Controls", "Nutrition", "DaySheetModal.xaml");

        foreach (var rows in new[] { "{Binding DayMacroRows}", "{Binding DayNutrientRows}" })
            Assert.Contains(sheet.Descendants(), element => Attribute(element, "BindableLayout.ItemsSource") == rows);
        Assert.Contains(sheet.Descendants(), element => Attribute(element, "Text") == "{Binding DayMenuTotalText}");
        Assert.Contains(sheet.Descendants(), element => Attribute(element, "Text") == "{Binding DayPlanUnknownNote}");
        Assert.DoesNotContain(sheet.Descendants(), element => element.Name.LocalName == "ActivityIndicator");
    }

    [Fact]
    public void TheMealEditorHasOneFilledActionAndNoOutlinedButtonsAroundItsFoods()
    {
        var sheet = Load("Controls", "Nutrition", "MealEditorModal.xaml");
        var list = sheet.Descendants().Single(element => element.Attributes().Any(item => item.Name.LocalName == "Name" && item.Value == "IngredientListRow"));

        Assert.DoesNotContain(list.Descendants(), element => Attribute(element, "Style") == "{StaticResource ButtonSecondary}");
        foreach (var command in new[] { "EditIngredientCommand", "RemoveIngredientCommand", "ToggleMealContextCommand", "OpenFoodFinderCommand", "StartSuggestedMealCommand" })
            Assert.Contains(list.Descendants(), element => Attribute(element, "Command").Contains(command, StringComparison.Ordinal));
        // Closing is the header's job, and the pinned action fades the row above it instead of cutting it.
        Assert.DoesNotContain(sheet.Descendants(), element => Attribute(element, "Text").Contains("Common_Cancel", StringComparison.Ordinal));
        Assert.Contains(sheet.Descendants(), element => element.Name.LocalName == "ScrollEdgeFade" &&
            Attribute(element, "Scroller") == "{x:Reference IngredientListRow}" && Attribute(element, "IsAtTop").Length == 0);
    }

    [Theory]
    [InlineData("DishDetailModal.xaml")]
    [InlineData("MealDetailModal.xaml")]
    [InlineData("FoodLogEntrySheet.xaml")]
    [InlineData("MealEditorModal.xaml")]
    public void ASheetWithAPinnedActionFadesWhatScrollsUnderItsEdges(string file)
    {
        var fades = Load("Controls", "Nutrition", file).Descendants()
            .Where(element => element.Name.LocalName == "ScrollEdgeFade" && Attribute(element, "Scroller").Length > 0).ToList();

        Assert.Single(fades, element => Attribute(element, "IsAtTop") == "True");
        Assert.Single(fades, element => Attribute(element, "IsAtTop").Length == 0);
    }

    [Fact]
    public void TheRowHasATargetForTheRecipeAndAFullSizeCheck()
    {
        var taps = Load("Controls", "Nutrition", "DayMenuRowView.xaml").Descendants()
            .Where(element => element.Name.LocalName == "TapGestureRecognizer").ToList();

        Assert.Contains(taps, tap => Attribute(tap, "Command").StartsWith("{Binding OpenCommand,", StringComparison.Ordinal));
        var check = taps.Single(tap => Attribute(tap, "Command").StartsWith("{Binding CheckCommand,", StringComparison.Ordinal)).Parent!.Parent!;
        Assert.Equal("{StaticResource BloomTargetSize}", Attribute(check, "WidthRequest"));
        Assert.Equal("{StaticResource BloomTargetSize}", Attribute(check, "HeightRequest"));
        Assert.Contains("CheckAccessibilityText", Attribute(check, "SemanticProperties.Description"));
    }

    [Fact]
    public void AnOpenMealShowsAPlusAndOnlyALoggedOneShowsACheck()
    {
        var row = Load("Controls", "Nutrition", "DayMenuRowView.xaml");
        var marks = row.Descendants().Where(element => element.Name.LocalName == "LogMark").ToList();

        // One mark for every row, the next meal too. It is a plus in a ring until it is on. A save still running
        // folds the plus but shows no check.
        var mark = Assert.Single(marks);
        Assert.Equal("True", Attribute(mark, "HasDisc"));
        Assert.Equal("{Binding IsEaten}", Attribute(mark, "IsOn"));
        Assert.Equal("{Binding IsSettling}", Attribute(mark, "IsWaiting"));
    }

    [Fact]
    public void AddMealAndDiaryStandInTheHeaderAndNothingIsPinnedOverTheMenu()
    {
        var root = Load("Pages", "Nutrition", "NutritionPage.xaml").Elements().Single(element => element.Name.LocalName == "Grid");
        var rows = root.Elements().ToList();
        var header = rows[0].Descendants().Where(element => element.Name.LocalName == "Button").ToList();

        Assert.Contains(header, button => Attribute(button, "Command") == "{Binding OpenMealEntryCommand}");
        Assert.Contains(header, button => Attribute(button, "AutomationId") == "OpenFoodLog");
        // The one thing under the list is the note, in a row of its own; no button is pinned there.
        var below = Assert.Single(rows, element => Attribute(element, "Grid.Row") == "2");
        Assert.Equal("LoggedNoteView", below.Name.LocalName);
        Assert.Equal("Auto,*,Auto", Attribute(root, "RowDefinitions").Replace(" ", string.Empty));
    }

    [Fact]
    public void ADishThatWasNotSavedOffersTryAgainInItsOwnRow()
    {
        var retry = Load("Controls", "Nutrition", "DayMenuRowView.xaml").Descendants()
            .Single(element => Attribute(element, "AutomationId") == "RetryPlannedMeal");

        Assert.Equal("{Binding CanRetry}", Attribute(retry, "IsVisible"));
        Assert.StartsWith("{Binding CheckCommand,", Attribute(retry, "Command"));
        Assert.Contains("RetryAccessibilityText", Attribute(retry, "SemanticProperties.Description"));
        // The row's own tap target must not swallow it.
        Assert.DoesNotContain(retry.Ancestors(), parent => parent.Elements().Any(child =>
            child.Name.LocalName.EndsWith(".GestureRecognizers", StringComparison.Ordinal)));
    }

    [Fact]
    public void ThePageOffersUndoAfterOneTapLogging()
    {
        var note = Load("Pages", "Nutrition", "NutritionPage.xaml").Descendants()
            .Single(element => Attribute(element, "AutomationId") == "LoggedNote");

        Assert.Equal("{Binding IsLoggedNoteVisible}", Attribute(note, "IsVisible"));
        Assert.Equal("LoggedNoteView", note.Name.LocalName);
        Assert.Contains(Load("Controls", "Nutrition", "LoggedNoteView.xaml").Descendants(), element => Attribute(element, "Command") == "{Binding UndoLoggedNoteCommand}");
    }

    [Fact]
    public void OnlyTheFailedNoteHasACloseButtonOfFullSize()
    {
        var close = Load("Controls", "Nutrition", "LoggedNoteView.xaml").Descendants()
            .Single(element => Attribute(element, "Command") == "{Binding DismissFailedLogsCommand}");

        Assert.Equal("{Binding IsFailedNoteVisible}", Attribute(close.Parent!, "IsVisible"));
        Assert.Equal("{StaticResource BloomTargetSize}", Attribute(close, "WidthRequest"));
        Assert.Equal("{StaticResource BloomTargetSize}", Attribute(close, "HeightRequest"));
        Assert.Equal("{loc:LocalizedText Nutrition_LoggedNote_Dismiss}", Attribute(close, "SemanticProperties.Description"));
    }

    [Fact]
    public void ThePageHostsTheRecipeAndLoadsItWhenItOpens()
    {
        var host = Load("Pages", "Nutrition", "NutritionPage.xaml").Descendants()
            .Single(element => element.Attribute(X + "TypeArguments")?.Value == "nutritionControls:DishDetailModal");
        Assert.Equal("{Binding IsDishDetailVisible}", Attribute(host, "IsVisible"));

        var codeBehind = File.ReadAllText(Path.Combine(UiRoot, "Pages", "Nutrition", "NutritionPage.xaml.cs"));
        Assert.Contains($"{host.Attribute(X + "Name")!.Value}.LoadIfNeededAsync(_viewModel.IsDishDetailVisible)", codeBehind);
        Assert.Contains("nameof(NutritionViewModel.IsDishDetailVisible)", codeBehind);

        var sheet = Load("Controls", "Nutrition", "DishDetailModal.xaml");
        foreach (var command in (string[])["LogDishDetailCommand", "ReplaceDishDetailCommand", "AdjustDishDetailCommand", "UndoDishDetailCommand"])
            Assert.Contains(sheet.Descendants(), element => element.Name.LocalName == "Button" && Attribute(element, "Command") == $"{{Binding {command}}}");
    }

    [Fact]
    public void AddFoodOffersSearchScanByHandAndCommonFoods()
    {
        var sheet = Load("Controls", "Nutrition", "FoodLogEntrySheet.xaml");

        Assert.Contains(sheet.Descendants(), element => Attribute(element, "Text").StartsWith("{Binding FoodSearchQuery", StringComparison.Ordinal));
        Assert.Contains(sheet.Descendants(), element => Attribute(element, "BindableLayout.ItemsSource") == "{Binding FoodSearchResults}");
        Assert.Contains(sheet.Descendants(), element => Attribute(element, "BindableLayout.ItemsSource") == "{Binding CommonFoods}");
        foreach (var id in (string[])["AddFoodScanBarcode", "AddFoodByHand", "AddFoodMore"])
            Assert.Single(sheet.Descendants(), element => Attribute(element, "AutomationId") == id);
    }

    private static string Attribute(XElement element, string name) => element.Attribute(name)?.Value ?? string.Empty;

    private static XElement Load(params string[] path) => XDocument.Load(Path.Combine([UiRoot, .. path])).Root!;

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src", "MuscleCuties.UI")))
            directory = directory.Parent;
        return directory?.FullName ?? Environment.CurrentDirectory;
    }
}
