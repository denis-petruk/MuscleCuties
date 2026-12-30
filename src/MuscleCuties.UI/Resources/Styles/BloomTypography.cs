namespace MuscleCuties.UI.Resources.Styles;

/// <summary>One role of the flat Bloom type ramp and the iOS Dynamic Type style it maps to.</summary>
public sealed record BloomTypeRole(
    string Name,
    double Size,
    string FontResource,
    string IosTextStyle,
    string StyleResource);

/// <summary>The approved flat Bloom type ramp (design.md#Type, geometry, components). Every size maps
/// to an iOS Dynamic Type style for scaling and never drops below 12 pt; the shared XAML styles carry
/// the matching sizes.</summary>
public static class BloomTypography
{
    /// <summary>The smallest permitted type size in the app.</summary>
    public const double MinimumSize = 12;

    /// <summary>The approved ramp: Literata SemiBold for title and hero numbers, Nunito for the rest.</summary>
    public static readonly IReadOnlyList<BloomTypeRole> Ramp = new[]
    {
        new BloomTypeRole("Title", 30, "AppFontDisplay", "UIFontTextStyleTitle1", "PageTitle"),
        new BloomTypeRole("Hero", 40, "AppFontDisplay", "UIFontTextStyleLargeTitle", "BloomHeroNumber"),
        new BloomTypeRole("HeroLarge", 64, "AppFontDisplay", "UIFontTextStyleLargeTitle", "BloomHeroNumberLarge"),
        new BloomTypeRole("Section", 19, "AppFontSemibold", "UIFontTextStyleTitle3", "SectionTitle"),
        new BloomTypeRole("Body", 17, "AppFontFamily", "UIFontTextStyleBody", "BodyLabel"),
        new BloomTypeRole("BodyStrong", 17, "AppFontSemibold", "UIFontTextStyleBody", "BodyStrong"),
        new BloomTypeRole("Support", 13, "AppFontFamily", "UIFontTextStyleFootnote", "MutedLabel"),
        new BloomTypeRole("Caption", 12, "AppFontFamily", "UIFontTextStyleCaption1", "CaptionLabel")
    };
}
