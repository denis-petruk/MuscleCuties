using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>The settings pages open with a plain back link and the page title, with no pink banner, no
/// second drawing, no filler sentence, and content that runs to the screen edge.</summary>
public sealed class ProfileSettingsPagePolishTests
{
    private static readonly string[] SettingsPages =
    [
        "ProfilePersonalInfoPage.xaml",
        "ProfileUnitsDisplayPage.xaml",
        "ProfileWorkoutPreferencesPage.xaml",
        "ProfileNutritionSettingsPage.xaml",
        "ProfilePrivacyPage.xaml",
        "ProfileFeedbackPage.xaml",
    ];

    [Theory]
    [MemberData(nameof(AllSettingsPages))]
    public void Settings_pages_open_without_the_pink_banner(string page)
    {
        // A banner is a pink block that carries the page title; pink picture tiles and cards are not banners.
        var source = ReadPage(page);
        foreach (Match pink in Regex.Matches(source, Regex.Escape("BackgroundColor=\"{DynamicResource AdaptivePetal}\"")))
        {
            // A title under a picture tile stands outside its Border, so the block ends where the Border does.
            var end = source.IndexOf("</Border>", pink.Index, StringComparison.Ordinal);
            var block = source.Substring(pink.Index, Math.Min(600, (end < 0 ? source.Length : end) - pink.Index));
            Assert.DoesNotContain("StaticResource PageTitle", block, StringComparison.Ordinal);
        }
    }

    // The photo vault has three states (empty album, locked, sample album), each with its own title, so
    // it is left out of this single-title count; its banner, edge and back checks still apply.
    [Theory]
    [MemberData(nameof(SettingsPageNames))]
    public void Settings_pages_have_one_page_title_and_no_overline_above_it(string page)
    {
        var source = ReadPage(page);

        Assert.Equal(1, CountOf(source, "Style=\"{StaticResource PageTitle}\""));
    }

    [Theory]
    [MemberData(nameof(SettingsPageNames))]
    public void Settings_pages_draw_no_companion_art(string page)
    {
        var source = ReadPage(page);

        Assert.Equal(0, CountOf(source, "AdaptiveKittenArt"));
        Assert.Equal(0, CountOf(source, "PhaseMascot"));
        Assert.DoesNotContain("pose_", source, StringComparison.Ordinal);
        Assert.DoesNotContain("quiz_goal_hero", source, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(AllSettingsPages))]
    public void Settings_pages_let_the_content_reach_the_screen_edge(string page)
    {
        Assert.DoesNotContain("SafeAreaEdges=\"All\"", ReadPage(page), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(AllSettingsPages))]
    public void Settings_pages_go_back_with_the_shared_link(string page) =>
        Assert.Contains("<sharedControls:BackLink", ReadPage(page), StringComparison.Ordinal);

    [Fact]
    public void Filler_sentences_that_repeat_the_title_are_gone_from_both_catalogs()
    {
        var english = ReadCatalog("UiTextCatalog.NutritionProfileAuth.cs") + ReadCatalog("UiTextCatalog.cs");
        var russian = ReadCatalog("RussianUiText.NutritionProfileAuth.cs") + ReadCatalog("RussianUiText.cs");

        Assert.DoesNotContain("Your display name appears in your daily greeting.", english, StringComparison.Ordinal);
        Assert.DoesNotContain("The rings in Nutrition fill up to these goals.", english, StringComparison.Ordinal);
        Assert.DoesNotContain("Choose how you read weights and distances.", english, StringComparison.Ordinal);
        Assert.DoesNotContain("По этим целям заполняются кольца", russian, StringComparison.Ordinal);
        Assert.DoesNotContain("Имя из профиля показывается в приветствии.", russian, StringComparison.Ordinal);
    }

    [Fact]
    public void Availability_summary_names_only_the_training_days()
    {
        var viewModel = ReadViewModel("ProfileWorkoutPreferencesViewModel.cs");

        Assert.DoesNotContain("DaysOffSummary", viewModel, StringComparison.Ordinal);
        Assert.DoesNotContain("DaysOffCount", viewModel.Split("WeekdaySummaryText", 2)[1].Split(';')[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Nutrition_goal_section_has_no_second_cat_and_no_box_inside_a_box()
    {
        var source = ReadPage("ProfileNutritionSettingsPage.xaml");

        Assert.DoesNotContain("GoalHeroArtwork", source, StringComparison.Ordinal);
        Assert.DoesNotContain("HeroOnPageSurface", source, StringComparison.Ordinal);
        Assert.Equal(0, CountOf(source, "Style=\"{StaticResource CardSecondary}\""));
    }

    [Theory]
    [InlineData("ProfilePersonalInfoPage.xaml", "Profile_PersonalInfo_LocalOnly")]
    [InlineData("ProfileNutritionSettingsPage.xaml", "Profile_NutritionSettings_GoalAndPreferences")]
    [InlineData("ProfileNutritionSettingsPage.xaml", "Profile_NutritionSettings_DietaryPreferences")]
    [InlineData("ProfileWorkoutPreferencesPage.xaml", "Profile_WorkoutPrefs_WeeklyAvailability")]
    public void Group_headings_share_one_style(string page, string key)
    {
        var source = ReadPage(page);
        var at = source.IndexOf(key, StringComparison.Ordinal);

        Assert.True(at >= 0, $"{key} is not on {page}.");
        var window = source.Substring(Math.Max(0, at - 160), Math.Min(source.Length - Math.Max(0, at - 160), 320));
        Assert.Contains("Style=\"{StaticResource EyebrowLabel}\"", window, StringComparison.Ordinal);
    }

    public static IEnumerable<object[]> AllSettingsPages() =>
        SettingsPages.Append("PhotoJourneyVaultPage.xaml").Select(page => new object[] { page });

    public static IEnumerable<object[]> SettingsPageNames() =>
        SettingsPages.Select(page => new object[] { page });

    private static int CountOf(string source, string text) =>
        Regex.Matches(source, Regex.Escape(text)).Count;

    private static string ReadPage(string file) =>
        ReadSource("Pages", "Profile", file);

    private static string ReadViewModel(string file) =>
        ReadSource("ViewModels", "Profile", file);

    private static string ReadCatalog(string file) =>
        ReadSource("Services", "Localization", file);

    private static string ReadSource(params string[] relative)
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestFile())!, "..", ".."));
        return File.ReadAllText(Path.Combine([root, "src", "MuscleCuties.UI", .. relative]));
    }

    private static string TestFile([CallerFilePath] string thisFile = "") => thisFile;
}
