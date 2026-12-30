using System.Xml.Linq;

namespace MuscleCuties.Core.Tests;

/// <summary>The sheet that shows a new plan before it replaces the current one.</summary>
public sealed class PlanPreviewSheetTests
{
    private static readonly XDocument Page = XDocument.Load(Path.Combine(Root(),
        "src", "MuscleCuties.UI", "Pages", "Workout", "StrengthPlanGenerationPage.xaml"));

    private static string Root()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "MuscleCuties.sln"))) folder = folder.Parent;
        return folder.FullName;
    }

    private static XElement With(string attribute, string value) =>
        Assert.Single(Page.Descendants(), item => (string?)item.Attribute(attribute) == value);

    [Fact]
    public void The_training_days_open_the_sheet_and_are_never_folded_away()
    {
        var days = With("BindableLayout.ItemsSource", "{Binding StrengthPreviewSessions}");
        Assert.DoesNotContain(days.Ancestors(), item => item.Name.LocalName == "Expander");
        foreach (var later in new[] { "{Binding ShowsActivitySchedule}", "{Binding HasPreviewNotes}", "{Binding HasActivityDecisions}" })
            Assert.True(XNode.DocumentOrderComparer.Compare(days, With("IsVisible", later)) < 0, later);
    }

    /// <summary>The notes are a few plain lines without a card, and what did not fit waits under the plan details.</summary>
    [Fact]
    public void The_notes_are_short_and_the_rest_is_under_the_details()
    {
        var sheet = With("IsOpen", "{Binding HasPreview}");
        var notes = With("IsVisible", "{Binding HasPreviewNotes}");
        Assert.DoesNotContain(notes.DescendantsAndSelf().Concat(notes.Ancestors().TakeWhile(item => item.Name.LocalName != "ScrollView")),
            item => item.Name.LocalName == "Border");
        Assert.DoesNotContain(sheet.Descendants(), item => ((string?)item.Attribute("Text"))?.Contains("VolumeNotice", StringComparison.Ordinal) == true);
        Assert.Contains(With("BindableLayout.ItemsSource", "{Binding PreviewDetailNotes}").Ancestors(),
            item => item.Name.LocalName == "Expander" && (string?)item.Attribute("IsVisible") == "{Binding HasPlanDetails}");
    }

    /// <summary>Rows keep their place from the first frame, before the saved copy or the server answers. The history is one
    /// line that is always there, so nothing below it moves when the sessions arrive.</summary>
    [Fact]
    public void The_form_opens_at_its_final_height()
    {
        With("IsVisible", "{Binding ShowsAvailability}");
        With("IsVisible", "{Binding ShowsStrengthStyle}");
        Assert.DoesNotContain(With("Text", "{Binding RecentTrainingSummary}").AncestorsAndSelf(),
            item => item.Attribute("IsVisible") is not null);
        Assert.Contains(With("BindableLayout.ItemsSource", "{Binding RecentTrainingWeeks}").Ancestors(),
            item => (string?)item.Attribute("IsVisible") == "{Binding IsTrainingDetailsExpanded}");
        Assert.Contains("ActionBand", (string?)With("FormFooter", "{x:Reference ActionBand}").Attribute("FormFooter"));
    }

    [Fact]
    public void The_sheet_has_one_title_and_the_shared_dimming()
    {
        var sheet = With("IsOpen", "{Binding HasPreview}");
        // Only the first layer is raised over the status bar, so that layer has to carry the dimming itself.
        Assert.Null(sheet.Attribute("BackgroundColor"));
        Assert.Equal("{StaticResource ModalBackdrop}", (string?)sheet.Elements().Single().Elements().First().Attribute("Style"));
        Assert.Equal("{loc:LocalizedText Workout_Generation_PreviewTitle}", (string?)Assert.Single(sheet.Descendants(),
            item => item.Name.LocalName == "ModalSheetHeader").Attribute("Title"));
        Assert.DoesNotContain(sheet.Descendants(), item => (string?)item.Attribute("Style") == "{StaticResource PageTitle}");
    }

    [Fact]
    public void The_page_says_once_that_the_current_plan_stays_and_has_one_way_out()
    {
        With("Text", "{Binding ReplacementDisclosureText}");
        With("Command", "{Binding BackCommand}");
        Assert.DoesNotContain(Page.Descendants(), item => ((string?)item.Attribute("Text"))?.Contains("KeepCurrentPlan", StringComparison.Ordinal) == true);
        Assert.Single(Page.Descendants(), item => (string?)item.Attribute("Style") == "{StaticResource PageTitle}");
    }

    [Fact]
    public void Nothing_is_cut_above_a_pinned_footer()
    {
        XNamespace xaml = "http:" + "/" + "/schemas.microsoft.com/winfx/2009/xaml";
        foreach (var name in new[] { "PlanScroll", "PreviewScroll" })
        {
            var scroll = Assert.Single(Page.Descendants(), item => (string?)item.Attribute(xaml + "Name") == name);
            Assert.Equal("ScrollEdgeFade", scroll.ElementsAfterSelf().First().Name.LocalName);
            Assert.Equal((string?)scroll.Attribute("Grid.Row"), (string?)scroll.ElementsAfterSelf().First().Attribute("Grid.Row"));
        }
    }
}
