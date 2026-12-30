namespace MuscleCuties.UI.Controls.Shared;

/// <summary>
///     Keeps an action footer pinned at standard text sizes and moves it into the scroll content at
///     accessibility sizes, where a tall wrapped footer would leave the body a narrow slit. One owner
///     for every page that needs this placement.
/// </summary>
public sealed class AdaptiveFooterPlacement : IDisposable
{
    private readonly Placement[] _placements;
    private readonly IDisposable _subscription;

    private AdaptiveFooterPlacement(Placement[] placements)
    {
        _placements = placements;
        _subscription = AccessibilityDecoration.SubscribeToTextSizeChanges(Apply);
        Apply();
    }

    /// <summary>Starts following the system text size for the given footers.</summary>
    public static AdaptiveFooterPlacement Attach(params Placement[] placements) => new(placements);

    /// <summary>Stops following the system text size.</summary>
    public void Dispose() => _subscription.Dispose();

    private void Apply()
    {
        var accessibility = AccessibilityDecoration.IsAccessibilityTextSize();
        foreach (var placement in _placements)
        {
            if (accessibility)
            {
                if (placement.ScrollContent.Children.Contains(placement.Footer))
                    continue;

                placement.Host.Children.Remove(placement.Footer);
                placement.ScrollContent.Children.Add(placement.Footer);
                continue;
            }

            if (placement.Host.Children.Contains(placement.Footer))
                continue;

            placement.ScrollContent.Children.Remove(placement.Footer);
            Grid.SetRow(placement.Footer, placement.HostRow);
            placement.Host.Children.Add(placement.Footer);
        }
    }

    /// <summary>One footer, the grid row that pins it, and the scroll content that holds it at AX sizes.</summary>
    public sealed record Placement(View Footer, Layout Host, Layout ScrollContent, int HostRow);
}
