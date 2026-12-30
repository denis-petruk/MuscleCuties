namespace MuscleCuties.UI.Controls.Shared;

/// <summary>How strongly a scroller's edge fades. A page at rest is clear, and a page that cannot be scrolled is always at
/// rest, whatever offset was last reported.</summary>
public static class ScrollEdgeFadeRule
{
    /// <summary>Offsets up to here are layout rounding or the end of a bounce, not reading further down.</summary>
    public const double RestingOffset = 4d;
    /// <summary>From here on the fade is complete.</summary>
    public const double FullOffset = 20d;

    /// <summary>The fade under a header: nothing at rest, complete once a row is really cut.</summary>
    /// <param name="offset">How far the content has moved up.</param>
    /// <param name="contentHeight">Height of everything that scrolls; zero while it is not known.</param>
    /// <param name="viewportHeight">Height of the scroller; zero while it is not known.</param>
    public static double AtTop(double offset, double contentHeight, double viewportHeight) =>
        Strength(IsKnown(contentHeight, viewportHeight) ? Math.Min(offset, contentHeight - viewportHeight) : offset);

    /// <summary>The fade above a pinned action: complete while rows are hidden below, nothing at the end of the list.</summary>
    /// <param name="offset">How far the content has moved up.</param>
    /// <param name="contentHeight">Height of everything that scrolls; zero while it is not known.</param>
    /// <param name="viewportHeight">Height of the scroller; zero while it is not known.</param>
    public static double AtBottom(double offset, double contentHeight, double viewportHeight) =>
        IsKnown(contentHeight, viewportHeight) ? Strength(contentHeight - viewportHeight - Math.Max(0d, offset)) : 0d;

    private static bool IsKnown(double contentHeight, double viewportHeight) => contentHeight > 0d && viewportHeight > 0d;

    private static double Strength(double hidden) =>
        double.IsFinite(hidden) ? Math.Clamp((hidden - RestingOffset) / (FullOffset - RestingOffset), 0d, 1d) : 0d;
}
