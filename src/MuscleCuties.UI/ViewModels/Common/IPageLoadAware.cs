namespace MuscleCuties.UI.ViewModels.Common;

/// <summary>
///     Contract a page reads to show neutral placeholders while its first load runs, and Retry when that load fails.
/// </summary>
public interface IPageLoadAware
{
    bool IsPageLoading { get; }

    /// <summary>True until the page has content, saved or live. It is already true before the load starts.</summary>
    bool IsContentPending => IsPageLoading;

    bool IsLoadError { get; set; }
    AsyncRelayCommand LoadDataCommand { get; }
}

/// <summary>What the shared first-load state shows over a page's own static layout.</summary>
public readonly record struct PageFirstLoadState(bool HoldsForm, bool ShowsError)
{
    /// <summary>A pending page keeps its layout and only holds its form; nothing ever covers it.</summary>
    public static PageFirstLoadState For(IPageLoadAware? page, bool suppressError) => page is null
        ? default
        : new(page.IsContentPending, page.IsLoadError && !suppressError);
}
