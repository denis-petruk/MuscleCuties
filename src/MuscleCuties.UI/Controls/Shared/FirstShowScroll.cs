namespace MuscleCuties.UI.Controls.Shared;

/// <summary>Opens a page at its top. iOS keeps the scroll offset when the rows above a scroll view appear late, which
/// would cut its first row. While the page settles, every layout change puts it back at the top.</summary>
public static class FirstShowScroll
{
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(3);

    /// <summary>Holds the top until the page has settled or she scrolls. Call it on the first show only, so returning to
    /// a tab keeps her place.</summary>
    public static void HoldTop(ScrollView scroll)
    {
        ArgumentNullException.ThrowIfNull(scroll);
        var content = scroll.Content;
        var released = false;

        void Release()
        {
            released = true;
            scroll.SizeChanged -= OnSizeChanged;
            scroll.Scrolled -= OnScrolled;
            if (content is not null)
                content.SizeChanged -= OnSizeChanged;
        }

        void OnSizeChanged(object? sender, EventArgs e) => scroll.Dispatcher.Dispatch(() =>
        {
            if (!released)
                MoveToTop(scroll);
        });

        void OnScrolled(object? sender, ScrolledEventArgs e)
        {
            if (IsTouched(scroll))
                Release();
        }

        scroll.SizeChanged += OnSizeChanged;
        scroll.Scrolled += OnScrolled;
        if (content is not null)
            content.SizeChanged += OnSizeChanged;
        OnSizeChanged(scroll, EventArgs.Empty);
        scroll.Dispatcher.DispatchDelayed(SettleTime, Release);
    }

    private static bool IsTouched(ScrollView scroll)
    {
#if IOS
        return scroll.Handler?.PlatformView is UIKit.UIScrollView native &&
               (native.Tracking || native.Dragging || native.Decelerating);
#else
        return true;
#endif
    }

    private static void MoveToTop(ScrollView scroll)
    {
#if IOS
        if (scroll.Handler?.PlatformView is UIKit.UIScrollView native)
        {
            if (!IsTouched(scroll))
                native.SetContentOffset(new CoreGraphics.CGPoint(0, -native.AdjustedContentInset.Top), false);
            return;
        }
#endif
        if (scroll.Handler is not null)
            _ = scroll.ScrollToAsync(0, 0, false);
    }
}
