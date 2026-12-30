using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MuscleCuties.Core.Tests;

/// <summary>
/// Source-level guards for the MAUI resource graph: XAML resource keys, theme lookups, fonts,
/// image files and palette-token discipline. They read the UI sources as text so they run in the
/// backend gate without referencing the MAUI project.
/// </summary>
public class UiResourceContractTests
{
    private static readonly string RepoRoot = FindRepositoryRoot();
    private static readonly string UiRoot = Path.Combine(RepoRoot, "src", "MuscleCuties.UI");
    private static readonly string ImageRoot = Path.Combine(UiRoot, "Resources", "Images");

    private static readonly Regex KeyDefinitionRegex = new(
        @"x:Key=""([^""]+)""", RegexOptions.Compiled);

    private static readonly Regex ResourceUseRegex = new(
        @"\{(?:Static|Dynamic)Resource\s+([^}\s]+)\s*\}", RegexOptions.Compiled);

    private static readonly Regex CommentRegex = new(
        @"<!--.*?-->", RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex HexColourRegex = new(
        @"#(?:[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})\b", RegexOptions.Compiled);

    private static readonly Regex FontAliasRegex = new(
        @"AddFont\(""([^""]+)"",\s*""([^""]+)""\)", RegexOptions.Compiled);

    private static readonly Regex LiteralFontFamilyRegex = new(
        @"FontFamily\s*=\s*""([^""{]+)""", RegexOptions.Compiled);

    private static readonly Regex XamlImageSourceRegex = new(
        @"(?:Source|ImageSource)=""([^""{]+\.(?:png|svg|jpg|jpeg|gif))""",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex CodeImageReferenceRegex = new(
        @"""(?<name>(?:activity|tab|phase|icon|nav|injury)_[A-Za-z0-9_\-]+\.(?:png|svg))""",
        RegexOptions.Compiled);

    private static readonly Regex AppThemeKeyRegex = new(
        @"AppThemeResources\.Get(?:Double|Thickness|String|Required<[^>]+>)\(\s*""([^""]+)""",
        RegexOptions.Compiled);

    private static readonly Regex AppThemeColorRegex = new(
        @"AppThemeResources\.GetColor\(\s*""([^""]+)""(?:\s*,\s*""([^""]+)"")?",
        RegexOptions.Compiled);

    private static readonly Regex DynamicResourceKeyRegex = new(
        @"SetDynamicResource\(\s*[^,]+,\s*""([^""]+)""", RegexOptions.Compiled);

    private static readonly Regex ApplicationResourceKeyRegex = new(
        @"Application\.Current\??\.Resources\[\s*""([^""]+)""", RegexOptions.Compiled);

    private static readonly Regex ApplicationResourceTryGetRegex = new(
        @"Application\.Current\??\.Resources\.TryGetValue\(\s*""([^""]+)""", RegexOptions.Compiled);

    [Theory]
    [InlineData("UiTextCatalog.WorkoutGeneration.cs", "About {0} min strength + {1} min optional walk", "About {0} min total")]
    [InlineData("RussianUiText.WorkoutGeneration.cs", "Около {0} мин силовой + {1} мин прогулки по желанию", "Всего около {0} мин")]
    public void WalkBreakdownDistinguishesStrengthOptionalWalkAndLegacyTotal(string file, string split, string total)
    {
        var catalog = File.ReadAllText(Path.Combine(UiRoot, "Services", "Localization", file));
        Assert.Contains($"[\"Workout_Generation_OptionalWalkSplit\"] = \"{split}\"", catalog);
        Assert.Contains($"[\"Workout_Generation_AllInEstimate\"] = \"{total}\"", catalog);
    }

    // The full views compile on iOS; these relationships must also survive a valid-but-wrong binding edit.
    // Closing runs after the lazy host is already hidden, so a wrap decided then ignores the sheet's
    // list and nests it in a second scroller. The next opening is drawn but takes no touch or focus.
    // Shell applies a page's query again when the user comes back to it, so a one-time request left in
    // the dictionary reopens Add meal after every visit to the diary.
    [Fact]
    public void QuickAddRequestIsConsumedWhenApplied()
    {
        var page = File.ReadAllText(Path.Combine(UiRoot, "Pages", "Nutrition", "NutritionPage.xaml.cs"));

        Assert.Contains("query.Remove(\"quickAdd\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public void ClosingASheetNeverRewrapsItsContent()
    {
        var sheet = File.ReadAllText(Path.Combine(UiRoot, "Controls", "Shared", "AnimatedModalView.cs"));

        Assert.Single(Regex.Matches(sheet, @"(?<!ScrollView\? )EnsureScrollBody\("));
        Assert.Contains("IsOpen ? EnsureScrollBody(surface)", sheet, StringComparison.Ordinal);
    }

    [Fact]
    public void A_way_onwards_is_drawn_and_never_typed_as_a_glyph()
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(UiRoot, "Services", "Localization"), "*.cs"))
            Assert.DoesNotContain("\u203A", File.ReadAllText(file), StringComparison.Ordinal);
        Assert.DoesNotContain("u203A", File.ReadAllText(Path.Combine(UiRoot, "Controls", "Shared", "BloomRuledRow.cs")), StringComparison.Ordinal);
    }

    /// <summary>No page types a chevron; the paused workout sheet is the one place still waiting for its drawn one.</summary>
    [Fact]
    public void No_control_or_page_types_a_chevron()
    {
        var typed = new Regex("[\u2039\u203A]|[ux]20(39|3A)", RegexOptions.IgnoreCase);

        foreach (var file in EnumerateUiFiles("*.xaml").Concat(EnumerateUiFiles("*.cs"))
                     .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}Localization{Path.DirectorySeparatorChar}")))
            Assert.False(typed.IsMatch(File.ReadAllText(file)), Path.GetFileName(file));
    }

    /// <summary>The save bar of a settings page sits under the scroller, comes with a change and never cuts a row.</summary>
    [Theory]
    [InlineData("ProfilePersonalInfoPage", "{Binding ShowsSaveBar}", "PersonalInfoSave")]
    [InlineData("ProfileUnitsDisplayPage", "{Binding ShowsSaveBar}", "UnitsSave")]
    [InlineData("ProfileNutritionSettingsPage", "{Binding ShowsSaveBar}", "NutritionSettingsSave")]
    [InlineData("ProfileWorkoutPreferencesPage", "{Binding ShowsFooter}", "WorkoutPrefsContinue")]
    [InlineData("ProfilePrivacyPage", "{Binding PhaseVisibility.HasPendingChoice}", null)]
    [InlineData("ProfileFeedbackPage", "{Binding ShowsActions}", null)]
    public void A_settings_action_appears_with_a_change_and_cuts_no_row(string name, string gate, string? button)
    {
        var page = XDocument.Load(Path.Combine(UiRoot, "Pages", "Profile", name + ".xaml"));
        XNamespace shared = "clr-namespace:MuscleCuties.UI.Controls.Shared";
        var gated = page.Descendants().Where(item => (string?)item.Attribute(shared + "SoftReveal.IsShown") == gate).ToArray();

        var fade = Assert.Single(gated, item => item.Name.LocalName == "ScrollEdgeFade");
        var footer = Assert.Single(gated, item => item != fade);
        Assert.Equal("1", (string?)fade.Attribute("Grid.Row"));
        Assert.Equal("2", (string?)footer.Attribute("Grid.Row"));
        var scroller = Assert.Single(page.Root!.Descendants(), item =>
            item.Name.LocalName == "ScrollView" && (string?)item.Attribute("Grid.Row") == "1");
        Assert.Null(scroller.Attribute("Grid.RowSpan"));
        if (button is not null)
            Assert.Single(footer.Descendants(), item => (string?)item.Attribute("AutomationId") == button);
    }

    [Fact]
    public void Account_pages_say_each_thing_once()
    {
        string Page(string folder, string name) => File.ReadAllText(Path.Combine(UiRoot, "Pages", folder, name + ".xaml"));

        var targets = Page("Profile", "ProfileNutritionSettingsPage");
        Assert.DoesNotContain("TodaySoFar", targets, StringComparison.Ordinal);
        Assert.DoesNotContain("BloomProgressRing", targets, StringComparison.Ordinal);
        Assert.DoesNotContain("CycleProgress", Page("Profile", "ProfilePrivacyPage"), StringComparison.Ordinal);
        Assert.DoesNotContain("CheckSpamHint", Page("Auth", "OtpVerificationPage"), StringComparison.Ordinal);

        // A plain picker has no box of its own inside the ruled list.
        var personal = XDocument.Load(Path.Combine(UiRoot, "Pages", "Profile", "ProfilePersonalInfoPage.xaml"));
        Assert.Equal("True", (string?)Assert.Single(personal.Descendants(), item =>
            item.Name.LocalName == "ThemedDatePicker" && ((string?)item.Attribute("Date") ?? "").Contains("BirthDate")).Attribute("IsPlain"));
    }

    [Fact]
    public void TrainWeekRetryIsSeparateFromTheSingleReadyActionOnBothRoots()
    {
        static System.Xml.Linq.XElement Root(string relative) =>
            System.Xml.Linq.XElement.Load(Path.Combine(UiRoot, relative));
        static string? Attribute(System.Xml.Linq.XElement node, string name) => (string?)node.Attribute(name);
        var train = Root("Pages/Workout/WorkoutPage.xaml");
        var details = Assert.Single(train.Descendants().Where(e => Attribute(e, "IsVisible") == "{Binding HasOverviewError}"));
        var retry = Assert.Single(details.Descendants().Where(e => e.Name.LocalName == "Button"));
        Assert.Equal("{Binding RetryOverviewCommand}", Attribute(retry, "Command"));
        var featured = Assert.Single(train.Descendants().Where(e => e.Name.LocalName == "WorkoutFeaturedSection"));
        // The section is the page's own layout, so it is there before the first answer too.
        Assert.Null(Attribute(featured, "IsVisible"));
        foreach (var path in new[] { "Controls/Workout/WorkoutFeaturedSection.xaml", "Controls/Dashboard/DashboardWorkoutCard.xaml" })
        {
            var controls = Root(path).Descendants().ToArray();
            Assert.Single(controls.Where(e => Attribute(e, "Text") == "{Binding ReadyStatusText}"));
            Assert.DoesNotContain(controls, e => Attribute(e, "Text") == "{Binding ReadyReasonText}");
            // A safety hold has a quiet button of its own; only one of them can be filled, and each has its own condition.
            var actions = controls.Where(e => Attribute(e, "Command") == "{Binding ReadyPrimaryCommand}").ToArray();
            Assert.Single(actions, e => Attribute(e, "Style") != "{StaticResource ButtonSecondary}");
            Assert.Equal(actions.Length, actions.Select(e => Attribute(e, "IsVisible")).Distinct().Count());
        }
    }

    [Fact]
    public void Session_footers_inside_the_page_frame_add_no_second_side_inset()
    {
        var page = XDocument.Load(Path.Combine(UiRoot, "Pages", "Workout", "WorkoutSessionPage.xaml"));
        foreach (var id in new[]
                 {
                     "WorkoutSessionFinishButton", "WorkoutSessionSaveWorkoutButton", "WorkoutSessionRetrySaveButton",
                     "WorkoutSessionSavedDoneButton", "WorkoutSessionWorkoutHistoryButton"
                 })
        {
            var button = Assert.Single(page.Descendants(), item => (string?)item.Attribute("AutomationId") == id);
            Assert.Equal("{StaticResource FramedFooterPadding}", (string?)button.Parent!.Attribute("Padding"));
        }
    }

    [Fact]
    public void General_strength_duration_uses_the_existing_validated_preferences_save()
    {
        var prefs = XDocument.Load(Path.Combine(UiRoot, "Pages", "Profile", "ProfileWorkoutPreferencesPage.xaml"));
        var picker = Assert.Single(prefs.Descendants(), item =>
            (string?)item.Attribute("AutomationId") == "ProfileGeneralStrengthDurationPicker");
        Assert.Equal("ThemedPicker", picker.Name.LocalName);
        Assert.Equal("{Binding GeneralStrengthDurationOptions}", (string?)picker.Attribute("ItemsSource"));
        Assert.Equal("{Binding SelectedGeneralStrengthDuration, Mode=TwoWay}", (string?)picker.Attribute("SelectedItem"));
        Assert.Equal("{Binding HasGeneralStrength}", (string?)picker.Parent?.Attribute("IsVisible"));
        Assert.Single(prefs.Descendants(), item => (string?)item.Attribute("Command") == "{Binding SaveCommand}");

        var viewModel = File.ReadAllText(Path.Combine(UiRoot, "ViewModels", "Profile", "ProfileWorkoutPreferencesViewModel.cs"));
        Assert.Contains(".SessionDurationChoices(WorkoutActivityDto.GeneralStrength)", viewModel);
        Assert.Contains("!WorkoutPreferencesConstraints.IsValidSessionDuration(WorkoutActivityDto.GeneralStrength, value.Value)", viewModel);
        Assert.Contains("activityType == WorkoutActivityDto.GeneralStrength && _generalStrengthDurationDraft is { } draft", viewModel);
        Assert.Contains("if (_savedActivitySessionDurationsMinutes.TryGetValue", viewModel);

        var style = MuscleCuties.UseCases.Features.Workout.Contracts.WorkoutActivityDto.GeneralStrength;
        var allowed = MuscleCuties.UseCases.Features.Profile.WorkoutPreferences.WorkoutPreferencesConstraints.SessionDurationChoices(style);
        Assert.Contains(45, allowed);
        Assert.Contains(60, allowed);
        Assert.DoesNotContain(47, allowed);
    }

    [Fact]
    public void Blocked_plan_edit_action_names_available_preferences_without_replacing_existing_navigation()
    {
        var page = XDocument.Load(Path.Combine(UiRoot, "Pages", "Workout", "StrengthPlanGenerationPage.xaml"));
        var edit = Assert.Single(page.Descendants(), item =>
            (string?)item.Attribute("AutomationId") == "StrengthPlanEditDetailsButton");
        Assert.Equal("{Binding PreviewEditDetailsText}", (string?)edit.Attribute("Text"));
        Assert.Equal("{Binding EditDetailsCommand}", (string?)edit.Attribute("Command"));
        Assert.Equal("{Binding ShowsEditDetailsPrimary}", (string?)edit.Attribute("IsVisible"));
        var viewModel = File.ReadAllText(Path.Combine(UiRoot, "ViewModels", "Workout", "StrengthPlanGenerationViewModel.cs"));
        Assert.Contains("StrengthPlanGenerationDisplayMapper.HasRecoverySpacingDurationLimit(Preview)", viewModel);
        Assert.Contains("Workout_Generation_EditTrainingDaysOrTime", viewModel);
    }

    [Fact]
    public void Plan_setup_can_edit_saved_availability_without_enabling_an_infeasible_preview()
    {
        var page = XDocument.Load(Path.Combine(UiRoot, "Pages", "Workout", "StrengthPlanGenerationPage.xaml"));
        XElement ById(string id) => Assert.Single(page.Descendants(),
            item => (string?)item.Attribute("AutomationId") == id);

        var edit = ById("StrengthPlanEditAvailabilityButton");
        Assert.Equal("CardTapTarget", edit.Name.LocalName);
        Assert.Equal("{Binding SavedAvailabilitySpokenText}", (string?)edit.Attribute("SemanticProperties.Description"));
        Assert.Equal("{loc:LocalizedText Workout_Generation_EditAvailability}", (string?)edit.Attribute("SemanticProperties.Hint"));
        Assert.Equal("{Binding EditDetailsCommand}", (string?)edit.Attribute("Command"));
        Assert.Equal("{Binding IsBeforePreview}", (string?)edit.Attribute("IsVisible"));
        Assert.Contains(edit.Ancestors(), item =>
            (string?)item.Attribute("IsVisible") == "{Binding ShowsAvailability}");
        Assert.Equal("{Binding EditDetailsCommand}", (string?)ById("StrengthPlanEditDetailsButton").Attribute("Command"));
        Assert.Equal("{Binding AcceptProposalCommand}", (string?)ById("StrengthPlanApplyButton").Attribute("Command"));
        Assert.Equal("{Binding UnavailableApplyReason}", (string?)ById("StrengthPlanApplyButton").Attribute("SemanticProperties.Hint"));
    }

    [Fact]
    public void Plan_block_reason_and_supported_recovery_share_the_apply_footer()
    {
        var page = XDocument.Load(Path.Combine(UiRoot, "Pages", "Workout", "StrengthPlanGenerationPage.xaml"));
        XElement ById(string id) => Assert.Single(page.Descendants(),
            item => (string?)item.Attribute("AutomationId") == id);
        var reason = ById("StrengthPlanApplyUnavailableReason");
        var apply = ById("StrengthPlanApplyButton");
        var recovery = ById("StrengthPlanEditDetailsButton");

        Assert.Same(apply.Parent, reason.Parent);
        Assert.Same(apply.Parent, recovery.Parent);
        Assert.True(XNode.DocumentOrderComparer.Compare(reason, apply) < 0);
        Assert.Equal("{Binding UnavailableApplyReason}", (string?)reason.Attribute("Text"));
        Assert.Equal("{Binding HasUnavailableApplyReason}", (string?)reason.Attribute("IsVisible"));
        Assert.Equal("{StaticResource BodyStrong}", (string?)reason.Attribute("Style"));
        Assert.Equal("{Binding AcceptProposalCommand}", (string?)apply.Attribute("Command"));
        Assert.Equal("{Binding ShowsEditDetailsPrimary}", (string?)recovery.Attribute("IsVisible"));
        Assert.Equal("{Binding EditDetailsCommand}", (string?)recovery.Attribute("Command"));
    }

    [Fact]
    public void Plan_preview_action_says_the_current_plan_stays_in_the_same_footer()
    {
        var page = XDocument.Load(Path.Combine(UiRoot, "Pages", "Workout", "StrengthPlanGenerationPage.xaml"));
        XElement ById(string id) => Assert.Single(page.Descendants(),
            item => (string?)item.Attribute("AutomationId") == id);
        var preview = ById("StrengthPlanGenerateButton");
        var stays = Assert.Single(page.Descendants(),
            item => (string?)item.Attribute("Text") == "{Binding ReplacementDisclosureText}");
        Assert.Same(preview.Parent, stays.Parent);
        Assert.Equal("{Binding ShowsReplacementDisclosure}", (string?)stays.Attribute("IsVisible"));

        XNamespace xaml = "http:" + "/" + "/schemas.microsoft.com/winfx/2009/xaml";
        var sheet = Assert.Single(page.Descendants(), item => (string?)item.Attribute(xaml + "Name") == "PreviewSheet");
        Assert.Equal("{StaticResource UiDimension760}", (string?)sheet.Attribute("MaximumHeightRequest"));
        Assert.Single(sheet.Descendants(), item => item.Name.LocalName == "ScrollView");
    }

    [Fact]
    public void Every_xaml_resource_reference_resolves()
    {
        var files = EnumerateUiFiles("*.xaml").ToArray();
        var globalKeys = ReadGlobalKeys();
        var keysByFile = files.ToDictionary(
            file => file,
            file => KeyDefinitionRegex.Matches(StripComments(File.ReadAllText(file)))
                .Select(match => match.Groups[1].Value)
                .ToHashSet(StringComparer.Ordinal),
            StringComparer.Ordinal);

        var missing = new List<string>();
        foreach (var file in files)
        {
            var text = StripComments(File.ReadAllText(file));
            var allowed = new HashSet<string>(globalKeys, StringComparer.Ordinal);
            allowed.UnionWith(keysByFile[file]);

            foreach (Match match in ResourceUseRegex.Matches(text))
            {
                var key = match.Groups[1].Value;
                if (!allowed.Contains(key))
                    missing.Add($"{Path.GetRelativePath(RepoRoot, file)}:{LineOf(text, match.Index)}: {key}");
            }
        }

        Assert.True(files.Length > 50, $"Only {files.Length} XAML files were scanned.");
        Assert.True(globalKeys.Count > 500, $"Only {globalKeys.Count} global resource keys were found.");
        Assert.True(
            missing.Count == 0,
            $"Found {missing.Count} XAML resource reference(s) with no definition:\n" +
            string.Join("\n", missing));
    }

    [Fact]
    public void Every_code_theme_key_exists()
    {
        var globalKeys = ReadGlobalKeys();
        var missing = new List<string>();
        var references = 0;

        foreach (var file in EnumerateUiFiles("*.cs"))
        {
            var text = File.ReadAllText(file);
            foreach (var (key, index) in ReadKeys(text, AppThemeKeyRegex))
                Check(file, text, key, index);
            foreach (var (key, index) in ReadKeys(text, AppThemeColorRegex))
                Check(file, text, key, index);
            foreach (var (key, index) in ReadKeys(text, DynamicResourceKeyRegex))
                Check(file, text, key, index);
            foreach (var (key, index) in ReadKeys(text, ApplicationResourceKeyRegex))
                Check(file, text, key, index);
            foreach (var (key, index) in ReadKeys(text, ApplicationResourceTryGetRegex))
                Check(file, text, key, index);
        }

        Assert.True(references > 0, "No code theme key was found, so this guard is not testing anything.");
        Assert.True(
            missing.Count == 0,
            $"Found {missing.Count} code theme key(s) with no definition:\n" +
            string.Join("\n", missing));

        void Check(string file, string text, string key, int index)
        {
            references++;
            if (!globalKeys.Contains(key))
                missing.Add($"{Path.GetRelativePath(RepoRoot, file)}:{LineOf(text, index)}: {key}");
        }
    }

    [Fact]
    public void Every_registered_font_and_font_family_resolves()
    {
        var mauiProgram = File.ReadAllText(Path.Combine(UiRoot, "MauiProgram.cs"));
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in FontAliasRegex.Matches(mauiProgram))
            aliases[match.Groups[2].Value] = match.Groups[1].Value;

        var missingFiles = aliases
            .Where(pair => !File.Exists(Path.Combine(UiRoot, "Resources", "Fonts", pair.Value)))
            .Select(pair => $"{pair.Key}: {pair.Value}")
            .ToArray();

        var unknownFamilies = new List<string>();
        foreach (var file in EnumerateUiFiles("*.xaml").Concat(EnumerateUiFiles("*.cs")))
        {
            foreach (Match match in LiteralFontFamilyRegex.Matches(File.ReadAllText(file)))
            {
                var family = match.Groups[1].Value;
                if (!aliases.ContainsKey(family))
                    unknownFamilies.Add($"{Path.GetRelativePath(RepoRoot, file)}: {family}");
            }
        }

        Assert.True(aliases.Count > 0, "No font alias was registered.");
        Assert.True(
            missingFiles.Length == 0,
            $"Registered font file(s) are missing:\n{string.Join("\n", missingFiles)}");
        Assert.True(
            unknownFamilies.Count == 0,
            $"Literal font family/families are not registered:\n{string.Join("\n", unknownFamilies)}");
    }

    [Fact]
    public void Every_referenced_image_has_a_source_file()
    {
        var sourceFiles = Directory.GetFiles(ImageRoot)
            .Select(Path.GetFileName)
            .Where(name => name is not null)
            .Select(name => name!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var references = new List<(string File, int Line, string Name)>();
        foreach (var file in EnumerateUiFiles("*.xaml"))
        {
            var text = File.ReadAllText(file);
            foreach (Match match in XamlImageSourceRegex.Matches(text))
                references.Add((file, LineOf(text, match.Index), match.Groups[1].Value));
        }

        foreach (var file in EnumerateUiFiles("*.cs"))
        {
            var text = File.ReadAllText(file);
            foreach (Match match in CodeImageReferenceRegex.Matches(text))
                references.Add((file, LineOf(text, match.Index), match.Groups["name"].Value));
        }

        var missing = references
            .Where(reference => !HasImageSource(reference.Name, sourceFiles))
            .Select(reference =>
                $"{Path.GetRelativePath(RepoRoot, reference.File)}:{reference.Line}: {reference.Name}")
            .ToArray();

        Assert.True(references.Count > 20, $"Only {references.Count} image reference(s) were found.");
        Assert.True(
            missing.Length == 0,
            $"Found {missing.Length} image reference(s) with no .png/.svg/.jpg source:\n" +
            string.Join("\n", missing));
    }

    [Fact]
    public void Hardcoded_colours_are_confined_to_palette_and_gradient_fades()
    {
        var files = EnumerateUiFiles("*.xaml")
            .Where(file => !string.Equals(Path.GetFileName(file), "Colors.xaml", StringComparison.Ordinal))
            .ToArray();
        var hardcoded = new List<string>();

        foreach (var file in files)
        {
            var text = StripComments(File.ReadAllText(file));
            foreach (Match match in HexColourRegex.Matches(text))
            {
                var value = match.Value;
                var opaque = value.Length == 7 ||
                             value.StartsWith("#FF", StringComparison.OrdinalIgnoreCase);
                if (opaque)
                {
                    hardcoded.Add($"{Path.GetRelativePath(RepoRoot, file)}:{LineOf(text, match.Index)}: {value} (opaque; use a palette key)");
                    continue;
                }

                var lineStart = text.LastIndexOf('\n', match.Index) + 1;
                var lineEnd = text.IndexOf('\n', match.Index);
                if (lineEnd < 0) lineEnd = text.Length;
                var line = text[lineStart..lineEnd];
                if (!line.Contains("<GradientStop", StringComparison.Ordinal) ||
                    !line.Contains("Color=", StringComparison.Ordinal))
                {
                    hardcoded.Add($"{Path.GetRelativePath(RepoRoot, file)}:{LineOf(text, match.Index)}: {value} (alpha outside a GradientStop fade)");
                }
            }
        }

        Assert.True(files.Length > 50, $"Only {files.Length} XAML files were scanned.");
        Assert.True(
            hardcoded.Count == 0,
            $"Found {hardcoded.Count} hardcoded colour(s); use a palette key, and keep alpha only on GradientStop fades:\n" +
            string.Join("\n", hardcoded));
    }

    [Fact]
    public void Tab_icons_have_light_and_dark_sources()
    {
        var appShell = File.ReadAllText(Path.Combine(UiRoot, "AppShell.xaml.cs"));
        var names = Regex.Matches(appShell, @"tab_(?<name>[a-z]+)\{suffix\}\.png")
            .Select(match => match.Groups["name"].Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var sourceFiles = Directory.GetFiles(ImageRoot)
            .Select(Path.GetFileName)
            .Where(name => name is not null)
            .Select(name => name!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = (from name in names
            from suffix in new[] { string.Empty, "_dark" }
            let file = $"tab_{name}{suffix}.svg"
            where !sourceFiles.Contains(file) && !sourceFiles.Contains(file.Replace(".svg", ".png", StringComparison.Ordinal))
            select file).ToArray();

        Assert.True(names.Length == 5, $"Found {names.Length} tab icon name(s); expected five.");
        Assert.True(missing.Length == 0, $"Missing tab icon source(s): {string.Join(", ", missing)}");
    }

    [Fact]
    public void Ready_geometry_dictionary_is_merged_with_all_reviewed_glyphs()
    {
        var app = File.ReadAllText(Path.Combine(UiRoot, "App.xaml"));
        Assert.Contains("Resources/Styles/ReadyPaths.xaml", app, StringComparison.Ordinal);
        var path = Path.Combine(UiRoot, "Resources", "Styles", "ReadyPaths.xaml");
        Assert.True(File.Exists(path), "ReadyPaths.xaml is missing.");
        var keys = KeyDefinitionRegex.Matches(File.ReadAllText(path))
            .Select(match => match.Groups[1].Value).ToArray();
        Assert.Equal(39, keys.Length);
        Assert.Equal(keys.Length, keys.Distinct(StringComparer.Ordinal).Count());
        foreach (var required in new[]
                 {
                     "ReadyPathCalendar", "ReadyPathClock", "ReadyPathCheck", "ReadyPathArrow", "ReadyPathBack",
                     "ReadyPathClose", "ReadyPathInfo", "ReadyPathPlus", "ReadyPathMinus", "ReadyPathLock",
                     "ReadyPathHeart", "ReadyPathPlay", "ReadyPathAdjust", "ReadyPathEquipment", "ReadyPathSets",
                     "ReadyPathTarget", "ReadyPathSwap", "ReadyPathUndo", "ReadyPathPause", "ReadyPathStop",
                     "ReadyPathWarning", "ReadyPathShield", "ReadyPathSync", "ReadyPathOffline", "ReadyPathHistory",
                     "ReadyPathEasier", "ReadyPathRest", "ReadyPathMove", "ReadyPathFood", "ReadyPathCycle",
                     "ReadyPathProgress", "ReadyPathDetail", "ReadyPathFinish", "ReadyPathHidden", "ReadyPathCollapsed",
                     "ReadyPathExpanded", "ReadyPathWalking", "ReadyPathNotes", "ReadyPathMuscle"
                 })
            Assert.Contains(required, keys);
    }

    // The name is kept for the contract history; the palette now has one Day and one Dusk set with no
    // phase combination, and the FlatBloomTokenContractTests guard the exact token table.
    [Fact]
    public void Adaptive_theme_has_all_ten_combinations_and_readable_roles()
    {
        var source = File.ReadAllText(Path.Combine(UiRoot, "Resources", "Styles", "AppThemeResources.cs"));
        var rows = Regex.Matches(source,
                "CreateTokens\\(AdaptiveAppearance\\.(\\w+), \"(#[0-9A-Fa-f]{6})\", \"(#[0-9A-Fa-f]{6})\", \"(#[0-9A-Fa-f]{6})\", \"(#[0-9A-Fa-f]{6})\", \"(#[0-9A-Fa-f]{6})\", \"(#[0-9A-Fa-f]{6})\", \"(#[0-9A-Fa-f]{6})\", \"(#[0-9A-Fa-f]{6})\"\\)")
            .Cast<Match>()
            .Select(match => (Appearance: match.Groups[1].Value,
                Canvas: match.Groups[2].Value, Ink: match.Groups[3].Value, Muted: match.Groups[4].Value,
                Accent: match.Groups[5].Value, OnAccent: match.Groups[6].Value, Petal: match.Groups[7].Value,
                Hairline: match.Groups[8].Value, InputEdge: match.Groups[9].Value))
            .ToArray();
        Assert.Equal(2, rows.Length);
        Assert.Equal(2, rows.Select(row => row.Appearance).Distinct().Count());
        Assert.DoesNotContain("CreateTokens(AdaptivePhaseState", source, StringComparison.Ordinal);
        foreach (var appearance in new[] { "Day", "Dusk" })
        {
            var row = Assert.Single(rows, item => item.Appearance == appearance);
            Assert.InRange(ContrastRatio(row.Ink, row.Canvas), 4.5, 21);
            Assert.InRange(ContrastRatio(row.Muted, row.Canvas), 4.5, 21);
            Assert.InRange(ContrastRatio(row.OnAccent, row.Accent), 4.5, 21);
            Assert.InRange(ContrastRatio(row.InputEdge, row.Canvas), 3, 21);
        }

        foreach (var role in new[]
                 {
                     "AdaptiveAction", "AdaptiveCanvas", "AdaptiveSurface", "AdaptiveInk", "AdaptiveOnAction",
                     "AdaptiveEdge", "AdaptiveHighlight", "AdaptiveAssetKey", "AdaptiveActionBrush",
                     "AdaptiveInkBrush", "AdaptiveOnActionBrush", "AdaptiveCanvasBrush", "AdaptiveSurfaceBrush",
                     "AdaptiveEdgeBrush", "AdaptiveHighlightBrush"
                 })
            Assert.Contains($"resources[\"{role}\"]", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Approved_bloom_assets_are_bundled_for_every_palette_and_map_appearance()
    {
        var sourceFiles = Directory.GetFiles(ImageRoot).Select(Path.GetFileName)
            .Where(name => name is not null).Select(name => name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var poses = new[]
        {
            "wave", "strength", "calendar", "progress", "meal", "lock", "comfort", "rest", "trophy"
        };
        var keys = new[] { "neutral", "rose", "sage", "honey", "plum" };
        foreach (var pose in poses)
        foreach (var key in keys)
            // The build turns an SVG into a PNG with the same name.
            Assert.True(sourceFiles.Contains($"bloom_{pose}_{key}.png") || sourceFiles.Contains($"bloom_{pose}_{key}.svg"),
                $"bloom_{pose}_{key} is missing.");
        foreach (var region in new[]
                 {
                     "base_front", "base_back", "quads", "hamstrings", "glutes", "calves", "chest", "core",
                     "upper_back", "abductors", "adductors", "lats", "delts", "biceps", "triceps"
                 })
        {
            Assert.Contains($"map_{region}_day.svg", sourceFiles);
            Assert.Contains($"map_{region}_dusk.svg", sourceFiles);
        }

        foreach (var retired in new[] { "quads", "hamstrings", "glutes", "calves" })
            Assert.DoesNotContain($"bloom_{retired}_rose.png", sourceFiles);

        var csproj = File.ReadAllText(Path.Combine(UiRoot, "MuscleCuties.UI.csproj"));
        Assert.Contains("Resources\\Images\\bloom_*.png", csproj, StringComparison.Ordinal);
        Assert.Contains("Resources\\Images\\map_*.svg", csproj, StringComparison.Ordinal);
    }

    [Fact]
    public void Ready_controls_bind_shared_roles_and_play_motion_once()
    {
        var adaptive = File.ReadAllText(Path.Combine(UiRoot, "Controls", "Shared", "AdaptiveKittenArt.cs"));
        Assert.Contains("SetDynamicResource(AssetKeyProperty, \"AdaptiveAssetKey\")", adaptive, StringComparison.Ordinal);
        Assert.Contains("AppThemeResources.AdaptiveThemeChanged", adaptive, StringComparison.Ordinal);
        Assert.Contains("AppThemeResources.CurrentTokens.AssetKey", adaptive, StringComparison.Ordinal);

        var mascot = File.ReadAllText(Path.Combine(UiRoot, "Controls", "Shared", "PhaseMascot.cs"));
        Assert.Contains("AdaptiveKittenArt", mascot, StringComparison.Ordinal);
        Assert.Contains("KittenArtPose.Comfort", mascot, StringComparison.Ordinal);

        var motion = File.ReadAllText(Path.Combine(UiRoot, "Controls", "Shared", "PageEntryMotion.cs"));
        foreach (var required in new[]
                 {
                     "MotionSettings.ReduceMotion", "ConditionalWeakTable", "UiMotionDuration220",
                     "UiMotionDuration160", "UiSpaceTight", "PlayCompanionAsync", "UiMotionDuration240",
                     "UiSpaceMicro"
                 })
            Assert.Contains(required, motion, StringComparison.Ordinal);
    }

    // Reduce Motion on the Ready surfaces: every animation in the app lives in a helper that reads the live
    // preference, and each animating path settles to its final state before any tween when it is on.
    [Fact]
    public void Ready_surface_motion_settles_immediately_under_reduce_motion()
    {
        var animationCall = new Regex(@"\.(?:FadeTo|TranslateTo|ScaleTo|RotateTo|LayoutTo)(?:Async)?\(|\.Animate\(|new Animation\(");
        var animating = Directory.GetFiles(UiRoot, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
                           !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(file => animationCall.IsMatch(File.ReadAllText(file)))
            .Select(file => Path.GetRelativePath(UiRoot, file).Replace('\\', '/'))
            .OrderBy(file => file, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            new[]
            {
                "Controls/Shared/CalmProgress.cs", "Controls/Shared/LogMotion.cs", "Controls/Shared/ModalTransition.cs",
                "Controls/Shared/PageEntryMotion.cs",
                "Controls/Shared/PhaseSaluteOverlay.xaml.cs", "Controls/Shared/SheetHeaderSwipe.cs", "Controls/Shared/SoftReveal.cs",
                "Pages/Workout/WorkoutSessionPage.xaml.cs"
            },
            animating);
        foreach (var file in animating)
            Assert.Contains("MotionSettings.ReduceMotion", File.ReadAllText(Path.Combine(UiRoot, file)), StringComparison.Ordinal);

        var settings = File.ReadAllText(Path.Combine(UiRoot, "Controls", "Shared", "MotionSettings.cs"));
        Assert.Contains("UIKit.UIAccessibility.IsReduceMotionEnabled", settings, StringComparison.Ordinal);
        Assert.DoesNotContain("static readonly bool", settings, StringComparison.Ordinal);

        void AssertSettlesBeforeTween(string source, string method, string settle)
        {
            var start = source.IndexOf(method, StringComparison.Ordinal);
            Assert.True(start >= 0, $"Missing {method}");
            var guard = source.IndexOf("if (MotionSettings.ReduceMotion)", start, StringComparison.Ordinal);
            var tween = animationCall.Match(source, start).Index;
            Assert.True(guard > start && guard < tween, $"{method} animates before reading Reduce Motion");
            var branch = source[guard..tween];
            Assert.Contains(settle, branch, StringComparison.Ordinal);
        }

        var entry = File.ReadAllText(Path.Combine(UiRoot, "Controls", "Shared", "PageEntryMotion.cs"));
        AssertSettlesBeforeTween(File.ReadAllText(Path.Combine(UiRoot, "Controls", "Shared", "CalmProgress.cs")),
            "private static void OnValueChanged(", "Show(view, target);");
        AssertSettlesBeforeTween(File.ReadAllText(Path.Combine(UiRoot, "Controls", "Shared", "LogMotion.cs")),
            "internal static void Run(", "show(to);");
        AssertSettlesBeforeTween(entry, "internal static async Task PlayAsync(", "Settle(target);");
        AssertSettlesBeforeTween(File.ReadAllText(Path.Combine(UiRoot, "Controls", "Shared", "SoftReveal.cs")),
            "private static void FadeIn(", "bar.Opacity = 1d;");
        AssertSettlesBeforeTween(entry, "internal static async Task PlayCompanionAsync(", "Settle(target);");
        var session = File.ReadAllText(Path.Combine(UiRoot, "Pages", "Workout", "WorkoutSessionPage.xaml.cs"));
        AssertSettlesBeforeTween(session, "_completionRevealed = true;", "ResetCompletionReveal();");

        foreach (var page in new[] { "Dashboard/DashboardPage.xaml.cs", "Workout/WorkoutPage.xaml.cs", "Workout/WorkoutSessionPage.xaml.cs" })
            Assert.Contains("PageEntryMotion.PlayAsync(PageRoot)",
                File.ReadAllText(Path.Combine(UiRoot, "Pages", page)), StringComparison.Ordinal);
        // Start and Resume open the session with an unanimated Shell navigation.
        Assert.Contains("GoToAsync(ShellNavigationRoute.ForShell(route), false)",
            File.ReadAllText(Path.Combine(UiRoot, "MauiProgram.cs")), StringComparison.Ordinal);
    }

    [Fact]
    public void First_load_never_covers_the_page_and_the_privacy_cover_uses_a_neutral_logo_and_bounded_restore()
    {
        string Read(params string[] relative) =>
            File.ReadAllText(Path.Combine(new[] { UiRoot }.Concat(relative).ToArray()));

        var overlayXaml = Read("Controls", "Shared", "PageLoadingOverlay.xaml");
        var overlayCode = Read("Controls", "Shared", "PageLoadingOverlay.xaml.cs");
        var helper = Read("Services", "Privacy", "ApplePrivacyShieldHelper.cs");
        var scene = Read("Platforms", "iOS", "SceneDelegate.cs");
        var appDelegate = Read("Platforms", "iOS", "AppDelegate.cs");
        var shell = Read("AppShell.xaml.cs");

        // The first load has no surface of its own: only a failure shows, as one card with Retry over the page's layout.
        Assert.DoesNotContain("ActivityIndicator", overlayXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("BackgroundColor", overlayXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("brand_wordmark", overlayXaml, StringComparison.Ordinal);
        Assert.Contains("VerticalOptions=\"End\"", overlayXaml, StringComparison.Ordinal);
        Assert.Contains("Dashboard_Shared_Retry", overlayXaml, StringComparison.Ordinal);
        Assert.Contains("SemanticScreenReader.Default.Announce", overlayCode, StringComparison.Ordinal);
        Assert.Contains("IsVisible = state.ShowsError", overlayCode, StringComparison.Ordinal);
        Assert.DoesNotContain("Task.Delay", overlayCode, StringComparison.Ordinal);

        Assert.True(File.Exists(Path.Combine(ImageRoot, "brand_wordmark_day.svg")));
        Assert.True(File.Exists(Path.Combine(ImageRoot, "brand_wordmark_dusk.svg")));
        Assert.Contains("brand_wordmark_day", helper, StringComparison.Ordinal);
        Assert.Contains("brand_wordmark_dusk", helper, StringComparison.Ordinal);
        Assert.Contains("AdaptivePhaseState.Neutral", helper, StringComparison.Ordinal);
        Assert.Contains("AdaptiveAppearance.Day", helper, StringComparison.Ordinal);
        Assert.Contains("AdaptiveAppearance.Dusk", helper, StringComparison.Ordinal);
        Assert.DoesNotContain("PrivacyShieldSurface", helper, StringComparison.Ordinal);
        Assert.DoesNotContain("UIBlurEffect", helper, StringComparison.Ordinal);
        Assert.DoesNotContain("SystemMaterial", helper, StringComparison.Ordinal);
        Assert.Contains("AccessibilityViewIsModal = true", helper, StringComparison.Ordinal);
        Assert.Contains("EndEditing(true)", helper, StringComparison.Ordinal);
        Assert.Contains("PerformWithoutAnimation", helper, StringComparison.Ordinal);
        Assert.Contains("RestoreTimeout", helper, StringComparison.Ordinal);
        Assert.Contains("ValidateProtectedReturnAsync", helper, StringComparison.Ordinal);
        Assert.Contains("ShowProtectedReturnRecoveryAsync", helper, StringComparison.Ordinal);
        Assert.Contains("CancelAfter(RestoreTimeout)", helper, StringComparison.Ordinal);

        Assert.Contains("RestoreAfterActivation", scene, StringComparison.Ordinal);
        Assert.DoesNotContain("HidePrivacyShield", scene, StringComparison.Ordinal);
        Assert.Contains("RestoreAfterActivation", appDelegate, StringComparison.Ordinal);
        Assert.DoesNotContain("HidePrivacyShield", appDelegate, StringComparison.Ordinal);

        Assert.Contains("ValidateProtectedReturnAsync", shell, StringComparison.Ordinal);
        Assert.Contains("ShowProtectedReturnRecoveryAsync", shell, StringComparison.Ordinal);
        Assert.Contains("_verifiedAccountUserId", shell, StringComparison.Ordinal);
        Assert.Contains("RevalidateReadyWorkoutAsync", shell, StringComparison.Ordinal);
        Assert.Contains("RefreshCommand.ExecuteAsync", shell, StringComparison.Ordinal);
        Assert.Contains("cancellationToken.ThrowIfCancellationRequested", shell, StringComparison.Ordinal);
    }

    private static double ContrastRatio(string first, string second)
    {
        var lighter = Math.Max(RelativeLuminance(first), RelativeLuminance(second));
        var darker = Math.Min(RelativeLuminance(first), RelativeLuminance(second));
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double RelativeLuminance(string hex)
    {
        var value = hex.TrimStart('#');
        double Channel(int index)
        {
            var channel = int.Parse(value.Substring(index, 2), System.Globalization.NumberStyles.HexNumber) / 255d;
            return channel <= 0.03928 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
    }

    private static bool HasImageSource(string name, HashSet<string> sourceFiles)
    {
        if (sourceFiles.Contains(name))
            return true;

        var extension = Path.GetExtension(name);
        if (string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase))
        {
            var svg = Path.ChangeExtension(name, ".svg");
            return sourceFiles.Contains(svg);
        }

        return false;
    }

    private static IEnumerable<(string Key, int Index)> ReadKeys(string text, Regex regex) =>
        regex.Matches(text).SelectMany(match => match.Groups.Cast<Group>().Skip(1))
            .Where(group => group.Success && group.Length > 0)
            .Select(group => (group.Value, group.Index));

    private static HashSet<string> ReadGlobalKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var relative in new[]
                 {
                     "App.xaml",
                     Path.Combine("Resources", "Styles", "Styles.xaml"),
                     Path.Combine("Resources", "Styles", "Colors.xaml"),
                     Path.Combine("Resources", "Styles", "ReadyPaths.xaml"),
                 })
        {
            foreach (Match match in KeyDefinitionRegex.Matches(File.ReadAllText(Path.Combine(UiRoot, relative))))
                keys.Add(match.Groups[1].Value);
        }

        return keys;
    }

    private static string StripComments(string text) =>
        CommentRegex.Replace(text, match => new string(match.Value.Select(character =>
            character == '\n' ? '\n' : ' ').ToArray()));

    private static int LineOf(string text, int index) =>
        index < 0 ? 0 : text.Take(index).Count(character => character == '\n') + 1;

    private static IEnumerable<string> EnumerateUiFiles(string pattern) =>
        Directory.EnumerateFiles(UiRoot, pattern, SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") &&
                           !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"));

    private static string FindRepositoryRoot()
    {
        var current = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(current))
        {
            if (File.Exists(Path.Combine(current, "MuscleCuties.sln")) ||
                Directory.Exists(Path.Combine(current, ".git")))
            {
                return current;
            }
            current = Directory.GetParent(current)?.FullName;
        }

        throw new InvalidOperationException(
            $"Could not locate repository root starting from '{AppContext.BaseDirectory}'.");
    }
}
