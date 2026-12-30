using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MuscleCuties.Core.Tests;

/// <summary>
/// Source-level guards for the flat Bloom base: one Day and one Dusk palette from design.md#Tokens,
/// no phase-driven colour, no hex literals in pages, the approved type ramp and geometry, and one
/// shared component for every listed control. They read UI sources as text so the backend gate can
/// run them without referencing the MAUI project.
/// </summary>
public class FlatBloomTokenContractTests
{
    private static readonly string RepoRoot = FindRepositoryRoot();
    private static readonly string UiRoot = Path.Combine(RepoRoot, "src", "MuscleCuties.UI");
    private static readonly string StyleRoot = Path.Combine(UiRoot, "Resources", "Styles");
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2009/xaml";

    private static readonly Regex CommentRegex = new(@"<!--.*?-->", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex HexColourRegex = new(@"#[0-9A-Fa-f]{3,8}\b", RegexOptions.Compiled);

    [Fact]
    public void Palette_has_exactly_one_day_and_one_dusk_set_matching_the_token_table()
    {
        var source = File.ReadAllText(Path.Combine(StyleRoot, "AppThemeResources.cs"));
        var rows = Regex.Matches(source,
                "CreateTokens\\(AdaptiveAppearance\\.(\\w+), \"(#[0-9A-Fa-f]{6})\", \"(#[0-9A-Fa-f]{6})\", \"(#[0-9A-Fa-f]{6})\", \"(#[0-9A-Fa-f]{6})\", \"(#[0-9A-Fa-f]{6})\", \"(#[0-9A-Fa-f]{6})\", \"(#[0-9A-Fa-f]{6})\", \"(#[0-9A-Fa-f]{6})\"\\)")
            .Cast<Match>()
            .Select(match => new
            {
                Appearance = match.Groups[1].Value,
                Canvas = match.Groups[2].Value,
                Ink = match.Groups[3].Value,
                Muted = match.Groups[4].Value,
                Accent = match.Groups[5].Value,
                OnAccent = match.Groups[6].Value,
                Petal = match.Groups[7].Value,
                Hairline = match.Groups[8].Value,
                InputEdge = match.Groups[9].Value
            })
            .ToArray();

        var expected = new Dictionary<string, (string Canvas, string Ink, string Muted, string Accent, string OnAccent,
            string Petal, string Hairline, string InputEdge)>
        {
            ["Day"] = ("#FFFAF6", "#422437", "#785864", "#982F55", "#FFFFFF", "#FBE6E7", "#EDDBD9", "#9E7D8A"),
            ["Dusk"] = ("#362A3B", "#FFF4F0", "#D4B6C1", "#FFB3C9", "#362A3B", "#503447", "#574455", "#9A7F96")
        };

        Assert.Equal(2, rows.Length);
        Assert.Equal(2, rows.Select(row => row.Appearance).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(expected.Keys.OrderBy(key => key, StringComparer.Ordinal),
            rows.Select(row => row.Appearance).OrderBy(key => key, StringComparer.Ordinal));
        foreach (var appearance in new[] { "Day", "Dusk" })
        {
            var row = Assert.Single(rows, item => item.Appearance == appearance);
            var want = expected[appearance];
            Assert.Equal(want.Canvas, row.Canvas);
            Assert.Equal(want.Ink, row.Ink);
            Assert.Equal(want.Muted, row.Muted);
            Assert.Equal(want.Accent, row.Accent);
            Assert.Equal(want.OnAccent, row.OnAccent);
            Assert.Equal(want.Petal, row.Petal);
            Assert.Equal(want.Hairline, row.Hairline);
            Assert.Equal(want.InputEdge, row.InputEdge);
            Assert.InRange(ContrastRatio(row.Ink, row.Canvas), 4.5, 21);
            Assert.InRange(ContrastRatio(row.Muted, row.Canvas), 4.5, 21);
            Assert.InRange(ContrastRatio(row.OnAccent, row.Accent), 4.5, 21);
            Assert.InRange(ContrastRatio(row.InputEdge, row.Canvas), 3, 21);
        }

        foreach (var role in new[]
                 {
                     "AdaptiveCanvas", "AdaptiveInk", "AdaptiveMuted", "AdaptiveAccent", "AdaptiveOnAccent",
                     "AdaptivePetal", "AdaptiveHairline", "AdaptiveInputEdge"
                 })
            Assert.Contains($"resources[\"{role}\"]", source, StringComparison.Ordinal);

        var colors = File.ReadAllText(Path.Combine(StyleRoot, "Colors.xaml"));
        Assert.Contains("<Color x:Key=\"AdaptiveCanvas\">#FFFAF6</Color>", colors, StringComparison.Ordinal);
        // One page colour: a second cream next to the canvas shows as a band behind pinned footers.
        Assert.Contains("<Color x:Key=\"PageBackground\">#FFFAF6</Color>", colors, StringComparison.Ordinal);
        Assert.Contains("<Color x:Key=\"AdaptiveInk\">#422437</Color>", colors, StringComparison.Ordinal);
        Assert.Contains("<Color x:Key=\"AdaptiveMuted\">#785864</Color>", colors, StringComparison.Ordinal);
        Assert.Contains("<Color x:Key=\"AdaptiveAccent\">#982F55</Color>", colors, StringComparison.Ordinal);
        Assert.Contains("<Color x:Key=\"AdaptivePetal\">#FBE6E7</Color>", colors, StringComparison.Ordinal);
        Assert.Contains("<Color x:Key=\"AdaptiveHairline\">#EDDBD9</Color>", colors, StringComparison.Ordinal);
        Assert.Contains("<Color x:Key=\"AdaptiveInputEdge\">#9E7D8A</Color>", colors, StringComparison.Ordinal);
        Assert.DoesNotContain("<LinearGradientBrush x:Key=\"AdaptiveCanvasBrush\"", colors, StringComparison.Ordinal);
        Assert.DoesNotContain("<LinearGradientBrush x:Key=\"AdaptiveSurfaceBrush\"", colors, StringComparison.Ordinal);
    }

    [Fact]
    public void No_colour_role_is_keyed_by_cycle_phase_and_phase_keys_are_cycle_scoped()
    {
        var source = File.ReadAllText(Path.Combine(StyleRoot, "AppThemeResources.cs"));
        Assert.Contains("GetAdaptiveTokens(AdaptiveAppearance appearance)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateTokens(AdaptivePhaseState", source, StringComparison.Ordinal);
        foreach (var phase in new[] { "Menstrual", "Follicular", "Ovulatory", "Luteal" })
            Assert.DoesNotContain($"AdaptivePhaseState.{phase}", source, StringComparison.Ordinal);

        var context = File.ReadAllText(Path.Combine(UiRoot, "Services", "Dashboard", "AdaptivePhaseContext.cs"));
        Assert.DoesNotContain("AppThemeResources", context, StringComparison.Ordinal);
        Assert.DoesNotContain("GetAdaptiveTokens", context, StringComparison.Ordinal);
        Assert.DoesNotContain("AdaptiveTheme", context, StringComparison.Ordinal);
        Assert.DoesNotContain("Color", context, StringComparison.Ordinal);
        Assert.DoesNotContain("Brush", context, StringComparison.Ordinal);

        var colors = File.ReadAllText(Path.Combine(StyleRoot, "Colors.xaml"));
        var phaseKeys = new Dictionary<string, string>
        {
            ["CycleKeyMenstrualFill"] = "#E7AFBF",
            ["CycleKeyFollicularFill"] = "#AFD6BE",
            ["CycleKeyOvulatoryFill"] = "#F0CC8E",
            ["CycleKeyLutealFill"] = "#D3BDEA"
        };
        foreach (var (key, hex) in phaseKeys)
        {
            Assert.Contains($"<Color x:Key=\"{key}\">{hex}</Color>", colors, StringComparison.Ordinal);
            var phaseHex = hex.TrimStart('#');
            var offenders = EnumerateUiFiles()
                .Where(file => !string.Equals(Path.GetFileName(file), "Colors.xaml", StringComparison.Ordinal))
                .Where(file => File.ReadAllText(file).Contains(phaseHex, StringComparison.OrdinalIgnoreCase))
                .Select(file => Path.GetRelativePath(UiRoot, file))
                .ToArray();
            Assert.True(offenders.Length == 0,
                $"Phase key colour {hex} appears outside Colors.xaml: {string.Join(", ", offenders)}");
        }

        var dashboardPaletteLeaf = Path.Combine("Services", "Dashboard", "PhaseThemePalette.cs");
        var users = EnumerateUiFiles()
            .Where(file => File.ReadAllText(file).Contains("PhaseThemePalette", StringComparison.Ordinal))
            .Select(file => Path.GetRelativePath(UiRoot, file))
            .ToArray();
        Assert.NotEmpty(users);
        foreach (var user in users)
            Assert.True(user.StartsWith(Path.Combine("ViewModels", "Cycle") + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                        string.Equals(user, dashboardPaletteLeaf, StringComparison.Ordinal),
                $"PhaseThemePalette must stay cycle-scoped, but {user} references it.");
    }

    [Fact]
    public void Pages_have_no_hex_literals_and_no_per_phase_dictionary_is_merged()
    {
        var pages = EnumerateUiFiles("*.xaml")
            .Where(file => Path.GetRelativePath(UiRoot, file).StartsWith($"Pages{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToArray();
        Assert.True(pages.Length > 20, $"Only {pages.Length} page XAML files were scanned.");

        // Hard source check: no hex literal of any kind belongs in a page. Colour comes from the two
        // palettes in Colors.xaml through named resources only.
        var offenders = new List<string>();
        foreach (var page in pages)
        {
            var text = CommentRegex.Replace(File.ReadAllText(page), string.Empty);
            foreach (Match match in HexColourRegex.Matches(text))
                offenders.Add($"{Path.GetRelativePath(UiRoot, page)}: {match.Value}");
        }

        Assert.True(offenders.Count == 0,
            $"Found {offenders.Count} hex literal(s) in pages:\n" + string.Join("\n", offenders));

        var app = File.ReadAllText(Path.Combine(UiRoot, "App.xaml"));
        var merged = Regex.Matches(app, "ResourceDictionary Source=\"([^\"]+)\"")
            .Cast<Match>().Select(match => match.Groups[1].Value).ToArray();
        Assert.Equal(
            new[] { "Resources/Styles/Colors.xaml", "Resources/Styles/Styles.xaml", "Resources/Styles/ReadyPaths.xaml" },
            merged);
        Assert.DoesNotContain(merged, source => source.Contains("phase", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Flat_surfaces_have_no_gradients_no_page_shadows_and_no_bitmaps_in_data_visuals()
    {
        var xaml = EnumerateUiFiles("*.xaml")
            .Where(file => !string.Equals(Path.GetFileName(file), "Colors.xaml", StringComparison.Ordinal))
            .ToArray();
        var gradientOffenders = new List<string>();
        foreach (var file in xaml)
        {
            var text = CommentRegex.Replace(File.ReadAllText(file), string.Empty);
            if (text.Contains("<LinearGradientBrush", StringComparison.Ordinal) ||
                text.Contains("<RadialGradientBrush", StringComparison.Ordinal) ||
                text.Contains("<GradientStop", StringComparison.Ordinal))
                gradientOffenders.Add(Path.GetRelativePath(UiRoot, file));
        }

        foreach (var file in EnumerateUiFiles("*.xaml.cs"))
        {
            var text = File.ReadAllText(file);
            if (text.Contains("LinearGradientBrush", StringComparison.Ordinal) ||
                text.Contains("RadialGradientBrush", StringComparison.Ordinal) ||
                text.Contains("GradientStop", StringComparison.Ordinal))
                gradientOffenders.Add(Path.GetRelativePath(UiRoot, file));
        }

        Assert.True(gradientOffenders.Count == 0,
            "Found gradient brush(es) in flat surfaces:\n" + string.Join("\n", gradientOffenders));

        var pages = xaml.Where(file => Path.GetRelativePath(UiRoot, file)
            .StartsWith($"Pages{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).ToArray();
        var shadowOffenders = new List<string>();
        foreach (var page in pages)
        {
            var text = CommentRegex.Replace(File.ReadAllText(page), string.Empty);
            if (text.Contains("<Shadow", StringComparison.Ordinal))
                shadowOffenders.Add($"{Path.GetRelativePath(UiRoot, page)}: <Shadow>");
            foreach (Match match in Regex.Matches(text, "Shadow\\s*=\\s*\"([^\"]*)\""))
            {
                if (!string.Equals(match.Groups[1].Value.Trim(), "{x:Null}", StringComparison.Ordinal))
                    shadowOffenders.Add($"{Path.GetRelativePath(UiRoot, page)}: {match.Value}");
            }
        }

        Assert.True(shadowOffenders.Count == 0,
            "Found shadow(s) in pages (only the ModalSurface sheet style in Styles.xaml may carry one):\n" +
            string.Join("\n", shadowOffenders));

        var visuals = new[]
        {
            Path.Combine("Controls", "Dashboard", "DashboardSparkline.cs"),
            Path.Combine("Controls", "Dashboard", "DashboardProgressRing.cs"),
            Path.Combine("Controls", "Dashboard", "DashboardTrendCard.xaml"),
            Path.Combine("Controls", "Cycle", "CyclePhaseOrbit.cs"),
            Path.Combine("Controls", "Cycle", "CycleMonthGrid.cs")
        };
        foreach (var visual in visuals)
        {
            var path = Path.Combine(UiRoot, visual);
            Assert.True(File.Exists(path), $"Missing data visual source {visual}.");
            var text = File.ReadAllText(path);
            Assert.False(
                Regex.IsMatch(text, @"Bitmap|ImageSource|<Image\\b|\\.png\\b|\\.jpg\\b|\\.jpeg\\b"),
                $"Data visual {visual} must be drawn, not a bitmap.");
        }

        var styles = File.ReadAllText(Path.Combine(StyleRoot, "Styles.xaml"));
        Assert.DoesNotContain("Property=\"Scale\" Value=\"0.96\"", styles, StringComparison.Ordinal);
        Assert.Contains("<x:Double x:Key=\"UiMotionDuration160\">160</x:Double>", styles, StringComparison.Ordinal);
        Assert.Contains("<VisualState x:Name=\"Pressed\">", styles, StringComparison.Ordinal);
        Assert.Contains("Property=\"Scale\" Value=\"0.98\"", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_font_size_is_at_least_12_points()
    {
        var colors = File.ReadAllText(Path.Combine(StyleRoot, "Colors.xaml"));
        var styles = File.ReadAllText(Path.Combine(StyleRoot, "Styles.xaml"));
        var numericResources = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var text in new[] { colors, styles })
        {
            foreach (Match match in Regex.Matches(text, "<x:Double x:Key=\"([^\"]+)\">([0-9.]+)</x:Double>"))
                numericResources[match.Groups[1].Value] = double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        }

        var rampKeys = numericResources.Keys
            .Where(key => key.StartsWith("UiFontSize", StringComparison.Ordinal) ||
                          key.StartsWith("BloomFontSize", StringComparison.Ordinal))
            .ToArray();
        Assert.True(rampKeys.Length >= 10, $"Only {rampKeys.Length} font size resources were found.");
        foreach (var key in rampKeys)
            Assert.True(numericResources[key] >= 12, $"{key} is below 12 pt: {numericResources[key]}");
        Assert.DoesNotContain("UiFontSize11", colors, StringComparison.Ordinal);

        var below = new List<string>();
        foreach (var file in EnumerateUiFiles("*.xaml"))
        {
            var text = File.ReadAllText(file);
            foreach (Match match in Regex.Matches(text, "FontSize=\"([^\"]+)\""))
            {
                var value = match.Groups[1].Value.Trim();
                double size;
                var resource = Regex.Match(value, "^\\{(?:Static|Dynamic)Resource\\s+([^}\\s]+)\\}$");
                if (resource.Success && numericResources.TryGetValue(resource.Groups[1].Value, out var resolved))
                    size = resolved;
                else if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out size))
                    continue;

                if (size < 12)
                    below.Add($"{Path.GetRelativePath(UiRoot, file)}: FontSize={value} ({size})");
            }
        }

        Assert.True(below.Count == 0, "Found font sizes below 12 pt:\n" + string.Join("\n", below));
    }

    [Fact]
    public void Type_geometry_and_shared_component_contract_is_present()
    {
        var colors = File.ReadAllText(Path.Combine(StyleRoot, "Colors.xaml"));
        var numeric = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var text in new[] { colors, File.ReadAllText(Path.Combine(StyleRoot, "Styles.xaml")) })
            foreach (Match match in Regex.Matches(text, "<x:Double x:Key=\"([^\"]+)\">([0-9.]+)</x:Double>"))
                numeric[match.Groups[1].Value] = double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        Assert.Equal(30, numeric["BloomFontSizeTitle"]);
        Assert.Equal(40, numeric["BloomFontSizeHeroMin"]);
        Assert.Equal(64, numeric["BloomFontSizeHeroMax"]);
        Assert.Equal(19, numeric["BloomFontSizeSection"]);
        Assert.Equal(17, numeric["BloomFontSizeBody"]);
        Assert.Equal(13, numeric["BloomFontSizeSupport"]);
        Assert.Equal(12, numeric["BloomFontSizeCaption"]);
        Assert.Equal(20, numeric["BloomPageMargin"]);
        Assert.Equal(16, numeric["BloomPageMarginCompact"]);
        Assert.Equal(24, numeric["BloomCardRadius"]);
        Assert.Equal(18, numeric["BloomControlRadius"]);
        Assert.Equal(52, numeric["BloomPrimaryButtonHeight"]);
        Assert.Equal(44, numeric["BloomTargetSize"]);
        Assert.Equal(44, numeric["PresentationMinimumTouchSize"]);
        Assert.Equal(52, numeric["PresentationActionButtonMinimumHeight"]);
        Assert.Contains("<x:Int32 x:Key=\"UiRadiusButton\">18</x:Int32>", colors, StringComparison.Ordinal);
        Assert.Contains("<x:String x:Key=\"AppFontDisplay\">LiterataSemibold</x:String>", colors, StringComparison.Ordinal);

        var fonts = Path.Combine(UiRoot, "Resources", "Fonts");
        Assert.True(new FileInfo(Path.Combine(fonts, "Literata-SemiBold.ttf")).Length > 100_000);
        Assert.True(File.Exists(Path.Combine(fonts, "OFL-Literata.txt")));
        Assert.Contains("Open Font License", File.ReadAllText(Path.Combine(fonts, "OFL-Literata.txt")), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(fonts, "OFL.txt")));
        Assert.Contains("fonts.AddFont(\"Literata-SemiBold.ttf\", \"LiterataSemibold\")",
            File.ReadAllText(Path.Combine(UiRoot, "MauiProgram.cs")), StringComparison.Ordinal);

        var styles = XDocument.Load(Path.Combine(StyleRoot, "Styles.xaml"));
        string Setter(string styleKey, string property) =>
            Style(styles, styleKey).Elements()
                .Where(element => element.Name.LocalName == "Setter" && (string?)element.Attribute("Property") == property)
                .Select(element => (string?)element.Attribute("Value"))
                .FirstOrDefault() ?? string.Empty;
        bool HasShadow(string styleKey) =>
            Style(styles, styleKey).Descendants().Any(element => element.Name.LocalName == "Shadow");

        Assert.Contains("AppFontDisplay", Setter("PageTitle", "FontFamily"));
        Assert.Contains("BloomFontSizeTitle", Setter("PageTitle", "FontSize"));
        Assert.Equal("-0.4", Setter("PageTitle", "CharacterSpacing"));
        Assert.Contains("AppFontDisplay", Setter("BloomHeroNumber", "FontFamily"));
        Assert.Contains("BloomFontSizeHeroMin", Setter("BloomHeroNumber", "FontSize"));
        Assert.Contains("BloomFontSizeHeroMax", Setter("BloomHeroNumberLarge", "FontSize"));
        Assert.Contains("BloomFontSizeSection", Setter("SectionTitle", "FontSize"));
        Assert.Contains("BloomFontSizeBody", Setter("BodyLabel", "FontSize"));
        Assert.Contains("BloomFontSizeSupport", Setter("MutedLabel", "FontSize"));
        Assert.Contains("BloomFontSizeCaption", Setter("CaptionLabel", "FontSize"));
        Assert.Contains("AdaptiveAccent", Setter("ButtonPrimary", "BackgroundColor"));
        Assert.Contains("BloomPrimaryButtonHeight", Setter("ButtonPrimary", "MinimumHeightRequest"));
        Assert.Contains("BloomFontSizeBody", Setter("ButtonPrimary", "FontSize"));
        Assert.Contains("AdaptiveInputEdge", Setter("ButtonSecondary", "BorderColor"));
        Assert.Contains("AdaptiveAccent", Setter("ButtonLink", "TextColor"));
        Assert.Contains("AdaptiveHairline", Setter("CardPrimary", "Stroke"));
        Assert.Contains("AdaptivePetal", Setter("CardSecondary", "BackgroundColor"));
        Assert.Contains("AdaptiveInputEdge", Setter("InputContainer", "Stroke"));

        var shadowed = styles.Descendants()
            .Where(element => element.Name.LocalName == "Style")
            .Where(style => style.Elements().Any(setter =>
                setter.Name.LocalName == "Setter" && (string?)setter.Attribute("Property") == "Shadow"))
            .Select(style => (string?)style.Attribute(Xaml + "Key"))
            .ToArray();
        Assert.Equal(new[] { "ModalSurface" }, shadowed);
        Assert.True(HasShadow("ModalSurface"));
        Assert.False(HasShadow("ButtonPrimary"));
        Assert.False(HasShadow("CardPrimary"));
        Assert.False(HasShadow("CardSecondary"));

        foreach (var control in new[]
                 {
                     ("BloomRuledRow.cs", "class BloomRuledRow"),
                     ("BloomArtCard.cs", "class BloomArtCard"),
                     ("BloomPictureTile.cs", "class BloomPictureTile"),
                     ("BloomStatPair.cs", "class BloomStatPair"),
                     ("BloomWeekStrip.cs", "class BloomWeekStrip"),
                     ("BloomSignupProgress.cs", "class BloomSignupProgress"),
                     ("BloomTabBar.cs", "class BloomTabBar")
                 })
        {
            var path = Path.Combine(UiRoot, "Controls", "Shared", control.Item1);
            Assert.True(File.Exists(path), $"{control.Item1} is missing.");
            Assert.Contains(control.Item2, File.ReadAllText(path), StringComparison.Ordinal);
        }

        var rampUsers = new Dictionary<string, double>
        {
            ["Title"] = 30, ["Hero"] = 40, ["HeroLarge"] = 64, ["Section"] = 19,
            ["Body"] = 17, ["BodyStrong"] = 17, ["Support"] = 13, ["Caption"] = 12
        };
        var rampSource = File.ReadAllText(Path.Combine(StyleRoot, "BloomTypography.cs"));
        var roles = Regex.Matches(rampSource,
                "new BloomTypeRole\\(\"(\\w+)\", ([0-9.]+), \"(\\w+)\", \"(\\w+)\", \"(\\w+)\"\\)")
            .Cast<Match>()
            .Select(match => new
            {
                Name = match.Groups[1].Value,
                Size = double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
                Font = match.Groups[3].Value,
                IosStyle = match.Groups[4].Value,
                StyleResource = match.Groups[5].Value
            })
            .ToArray();
        Assert.Equal(rampUsers.Count, roles.Length);
        foreach (var role in roles)
        {
            Assert.Equal(rampUsers[role.Name], role.Size);
            Assert.True(role.Size >= 12, $"{role.Name} is below 12 pt.");
            Assert.Contains("UIFontTextStyle", role.IosStyle, StringComparison.Ordinal);
            Assert.NotNull(Style(styles, role.StyleResource));
            Assert.Contains(role.Font, colors, StringComparison.Ordinal);
        }
    }

    private static XElement Style(XDocument styles, string key) =>
        styles.Descendants().Single(element =>
            element.Name.LocalName == "Style" && (string?)element.Attribute(Xaml + "Key") == key);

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
            var channel = int.Parse(value.Substring(index, 2), NumberStyles.HexNumber) / 255d;
            return channel <= 0.03928 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
    }

    private static IEnumerable<string> EnumerateUiFiles(string pattern = "*") =>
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
                return current;
            current = Directory.GetParent(current)?.FullName;
        }

        throw new InvalidOperationException(
            $"Could not locate repository root starting from '{AppContext.BaseDirectory}'.");
    }
}
