using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>A sheet says its title once, in its bar; the content starts with the thing itself.</summary>
public sealed class SheetTitleTests
{
    private static readonly string Ui = UiRoot();

    public static TheoryData<string, int> Sheets()
    {
        var data = new TheoryData<string, int>();
        foreach (var file in Directory.EnumerateFiles(Ui, "*.xaml", SearchOption.AllDirectories)
                     .Select(path => Path.GetRelativePath(Ui, path).Replace('\\', '/'))
                     .Where(path => path.StartsWith("Controls/", StringComparison.Ordinal) || path.StartsWith("Pages/", StringComparison.Ordinal))
                     .Order(StringComparer.Ordinal))
            for (var index = 0; index < SheetsIn(file).Count; index++)
                data.Add(file, index);
        return data;
    }

    [Theory]
    [MemberData(nameof(Sheets))]
    public void The_title_is_written_once(string file, int index)
    {
        var sheet = SheetsIn(file)[index];
        var header = sheet.Descendants().FirstOrDefault(item => item.Name.LocalName == "ModalSheetHeader");
        var title = header is not null
            ? (string?)header.Attribute("Title")
            : (string?)sheet.Descendants().FirstOrDefault(item => Style(item) is "ModalTitle" or "PageTitle")?.Attribute("Text");
        if (title is null) return; // The title is set in code or lives in the shared content view.
        Assert.Equal(header is null ? 1 : 0, sheet.Descendants().Count(item =>
            item.Name.LocalName == "Label" && (string?)item.Attribute("Text") == title));
    }

    [Fact]
    public void Technique_starts_with_the_exercise_and_its_muscles()
    {
        var sheet = SheetWith("Pages/Workout/WorkoutSessionPage.xaml", "{Binding IsTechniqueVisible}");
        Assert.Equal(["{Binding TechniqueExerciseName}", "{Binding TechniqueTargetsText}"],
            Labels(sheet).Take(2));
        Assert.Single(sheet.Descendants(), item => item.Name.LocalName == "ScrollEdgeFade");
    }

    [Fact]
    public void Technique_closes_with_its_cross_only()
    {
        var sheet = SheetWith("Pages/Workout/WorkoutSessionPage.xaml", "{Binding IsTechniqueVisible}");
        Assert.DoesNotContain(sheet.Descendants(), item => item.Name.LocalName == "Button" &&
            (string?)item.Attribute("Command") == "{Binding CloseTechniqueCommand}");
        // The footer holds the pain report alone, so without a live set there is none.
        var pain = Assert.Single(sheet.Descendants(), item => (string?)item.Attribute("Command") == "{Binding TechniqueReportPainCommand}");
        Assert.Equal("{Binding IsTechniqueLive}", (string?)(pain.Attribute("IsVisible") ?? pain.Parent!.Attribute("IsVisible")));
    }

    /// <summary>A gap between columns stays when the back button is hidden and pushed the title off the content edge.</summary>
    [Fact]
    public void A_sheet_title_starts_at_the_content_edge()
    {
        var bar = XDocument.Load(Path.Combine(Ui, "Controls", "Shared", "ModalSheetHeader.xaml")).Root!.Elements()
            .Single(item => item.Name.LocalName == "Grid");
        Assert.Equal("0", (string?)bar.Attribute("ColumnSpacing"));
    }

    /// <summary>MAUI paints a BoxView's colour by drawing, and does not draw again when a sheet that was built hidden
    /// gets its size. The base of all sheets dims with a plain view background instead, which has nothing to redraw.</summary>
    [Fact]
    public void Every_sheet_is_dimmed_by_its_shared_base_and_by_nothing_else()
    {
        foreach (var file in Directory.EnumerateFiles(Ui, "*.xaml", SearchOption.AllDirectories)
                     .Where(file => !file.Contains("/obj/", StringComparison.Ordinal) && !file.EndsWith("Colors.xaml", StringComparison.Ordinal)))
            Assert.DoesNotContain("ModalScrim", File.ReadAllText(file), StringComparison.Ordinal);
        var backdrop = XDocument.Load(Path.Combine(Ui, "Resources", "Styles", "Styles.xaml")).Descendants()
            .Single(item => item.Attributes().Any(attribute => attribute.Name.LocalName == "Key" && attribute.Value == "ModalBackdrop"));
        Assert.Equal("{StaticResource Transparent}", (string?)backdrop.Elements()
            .Single(item => (string?)item.Attribute("Property") == "BackgroundColor").Attribute("Value"));

        var source = File.ReadAllText(Path.Combine(Ui, "Controls", "Shared", "AnimatedModalView.cs"));
        Assert.Contains("SetDynamicResource(BackgroundColorProperty, \"ModalScrim\");", source, StringComparison.Ordinal);
        // The strip over the status bar does not depend on a home indicator or on a settled bottom margin.
        var measure = source[source.IndexOf("private void ApplyBottomSafeAreaBleed()", StringComparison.Ordinal)..];
        Assert.InRange(measure.IndexOf("DimStatusBar(", StringComparison.Ordinal), 0, measure.IndexOf("if (bottom <= 0)", StringComparison.Ordinal));
    }

    /// <summary>The tap area carries the height itself: a centred grid stayed 44 pt high around an 18 pt button.</summary>
    [Fact]
    public void Back_is_one_control_with_a_full_touch_target_on_every_page()
    {
        var target = Assert.Single(XDocument.Load(Path.Combine(Ui, "Controls", "Shared", "BackLink.xaml")).Descendants(),
            item => item.Name.LocalName == "CardTapTarget");
        Assert.Equal("{StaticResource BloomTargetSize}", (string?)target.Attribute("MinimumHeightRequest"));
        foreach (var (page, count) in new[] { ("StrengthPlanGenerationPage", 1), ("WorkoutHistoryPage", 1), ("WorkoutSessionPage", 2) })
        {
            var text = File.ReadAllText(Path.Combine(Ui, "Pages", "Workout", page + ".xaml"));
            Assert.Equal(count + 1, text.Split("<sharedControls:BackLink").Length);
        }
        foreach (var path in Directory.EnumerateFiles(Path.Combine(Ui, "Pages"), "*.xaml", SearchOption.AllDirectories))
            Assert.DoesNotMatch("M15 (19l-7-7 7-7|5l-7 7 7 7)", File.ReadAllText(path));
    }

    [Fact]
    public void Move_starts_with_the_workout_and_the_day_it_is_on()
    {
        var sheet = SheetWith("Pages/Workout/WorkoutPage.xaml", "{Binding IsRescheduleModalVisible}");
        var labels = Labels(sheet).ToList();
        Assert.StartsWith("{Binding ReschedulingWorkoutTitle", labels[0], StringComparison.Ordinal);
        Assert.Equal("{Binding RescheduleCurrentDayText}", labels[1]);
        Assert.Single(sheet.Descendants(), item => item.Name.LocalName == "ScrollEdgeFade");
    }

    [Fact]
    public void The_plan_comparison_is_as_tall_as_its_content_and_closes_with_its_cross_only()
    {
        var sheet = SheetWith("Pages/Workout/WorkoutPage.xaml", "{Binding IsReplacementReviewVisible}");
        var body = Assert.Single(sheet.Descendants(), item => item.Name.LocalName == "ScrollView");
        Assert.Null(body.Attribute("HeightRequest"));
        Assert.Equal("{Binding ReplacementTitle}", (string?)Assert.Single(sheet.Descendants(),
            item => item.Name.LocalName == "ModalSheetHeader").Attribute("Title"));
        var name = (string?)body.Attributes().Single(item => item.Name.LocalName == "Name");
        var fades = sheet.Descendants().Where(item => item.Name.LocalName == "ScrollEdgeFade").ToList();
        Assert.Equal([null, "True"], fades.Select(item => (string?)item.Attribute("IsAtTop")).Order());
        Assert.All(fades, item => Assert.Equal($"{{x:Reference {name}}}", (string?)item.Attribute("Scroller")));
        Assert.DoesNotContain(sheet.Descendants(), item => item.Name.LocalName == "Button" &&
            (string?)item.Attribute("Command") == "{Binding CloseReplacementReviewCommand}");
        // Without anything to confirm there is no empty band under the text.
        var confirm = Assert.Single(sheet.Descendants(), item => (string?)item.Attribute("Command") == "{Binding ConfirmReplacementCommand}");
        Assert.Equal("{Binding ShowsConfirmReplacement}", (string?)confirm.Attribute("IsVisible"));
        Assert.Equal("Grid", confirm.Parent!.Name.LocalName);
    }

    /// <summary>The bar of the diary sheet names the open form, so no form repeats it.</summary>
    [Theory]
    [InlineData("FoodLogRecipeBuilderView", "Nutrition_Recipe_Title")]
    [InlineData("FoodLogQuickCaloriesView", "Nutrition_QuickAdd_Title")]
    [InlineData("FoodLogBarcodeView", "Nutrition_FoodLog_ManualBarcodeLookup")]
    public void A_diary_form_leaves_its_title_to_the_bar(string view, string key) =>
        Assert.DoesNotContain(key, File.ReadAllText(Path.Combine(Ui, "Controls", "Nutrition", view + ".xaml")), StringComparison.Ordinal);

    [Fact]
    public void The_meal_editor_names_the_barcode_step_only_in_its_bar() =>
        Assert.DoesNotContain("Nutrition_FoodLog_ManualBarcodeLookup",
            File.ReadAllText(Path.Combine(Ui, "Controls", "Nutrition", "MealEditorModal.xaml")), StringComparison.Ordinal);

    private static IEnumerable<string> Labels(XElement sheet) =>
        sheet.Descendants().Where(item => item.Name.LocalName == "Label").Select(item => (string?)item.Attribute("Text") ?? string.Empty);

    private static XElement SheetWith(string file, string isOpen) =>
        Assert.Single(SheetsIn(file), item => (string?)item.Attribute("IsOpen") == isOpen);

    private static List<XElement> SheetsIn(string file) =>
        XDocument.Load(Path.Combine(Ui, file)).Descendants().Where(item => item.Name.LocalName == "AnimatedModalView").ToList();

    private static string? Style(XElement item) =>
        ((string?)item.Attribute("Style"))?.Replace("{StaticResource ", string.Empty, StringComparison.Ordinal).TrimEnd('}');

    private static string UiRoot([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "src", "MuscleCuties.UI"));
}
