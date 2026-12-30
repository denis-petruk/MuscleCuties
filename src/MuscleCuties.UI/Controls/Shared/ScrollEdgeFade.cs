namespace MuscleCuties.UI.Controls.Shared;

/// <summary>A short fade at the edge of a scroller, above a pinned action or under a fixed header, so a row dissolves into
/// the page instead of being cut through the middle of a line. It takes no touches and is silent for the screen reader.</summary>
public sealed class ScrollEdgeFade : ContentView
{
    /// <summary>Backs <see cref="Surface"/>.</summary>
    public static readonly BindableProperty SurfaceProperty = BindableProperty.Create(
        nameof(Surface),
        typeof(Color),
        typeof(ScrollEdgeFade),
        propertyChanged: static (bindable, _, _) => ((ScrollEdgeFade)bindable).UpdateBackground());

    /// <summary>Backs <see cref="IsAtTop"/>.</summary>
    public static readonly BindableProperty IsAtTopProperty = BindableProperty.Create(
        nameof(IsAtTop),
        typeof(bool),
        typeof(ScrollEdgeFade),
        false,
        propertyChanged: static (bindable, _, _) => ((ScrollEdgeFade)bindable).ApplyEdge());

    /// <summary>Backs <see cref="Scroller"/>.</summary>
    public static readonly BindableProperty ScrollerProperty = BindableProperty.Create(
        nameof(Scroller),
        typeof(View),
        typeof(ScrollEdgeFade),
        propertyChanged: static (bindable, oldValue, newValue) => ((ScrollEdgeFade)bindable).Attach((View?)oldValue, (View?)newValue));

    private View? _content;
    private bool _isFollowQueued;
    private double _listOffset;

    /// <summary>Follows the active canvas, so the fade ends in the page's own colour in every appearance.</summary>
    public ScrollEdgeFade()
    {
        HeightRequest = 28;
        VerticalOptions = LayoutOptions.End;
        InputTransparent = true;
        AutomationProperties.SetIsInAccessibleTree(this, false);
        SetDynamicResource(SurfaceProperty, "AdaptiveCanvas");
    }

    /// <summary>The page colour the content dissolves into.</summary>
    public Color? Surface
    {
        get => (Color?)GetValue(SurfaceProperty);
        set => SetValue(SurfaceProperty, value);
    }

    /// <summary>True when the fade sits under a fixed header instead of above a pinned action.</summary>
    public bool IsAtTop
    {
        get => (bool)GetValue(IsAtTopProperty);
        set => SetValue(IsAtTopProperty, value);
    }

    /// <summary>The scroll view or list this edge belongs to. With it the fade shows only while rows are really hidden
    /// behind the edge; without it the fade is always there.</summary>
    public View? Scroller
    {
        get => (View?)GetValue(ScrollerProperty);
        set => SetValue(ScrollerProperty, value);
    }

    private void ApplyEdge()
    {
        VerticalOptions = IsAtTop ? LayoutOptions.Start : LayoutOptions.End;
        UpdateBackground();
        Follow();
    }

    private void Attach(View? oldScroller, View? newScroller)
    {
        if (oldScroller is not null)
        {
            oldScroller.SizeChanged -= OnLayoutChanged;
            oldScroller.Loaded -= OnLayoutChanged;
            oldScroller.PropertyChanged -= OnScrollerPropertyChanged;
            if (oldScroller is ScrollView oldPage) oldPage.Scrolled -= OnPageScrolled;
            if (oldScroller is ItemsView oldList) oldList.Scrolled -= OnListScrolled;
        }

        if (newScroller is not null)
        {
            newScroller.SizeChanged += OnLayoutChanged;
            newScroller.Loaded += OnLayoutChanged;
            newScroller.PropertyChanged += OnScrollerPropertyChanged;
            if (newScroller is ScrollView newPage) newPage.Scrolled += OnPageScrolled;
            if (newScroller is ItemsView newList) newList.Scrolled += OnListScrolled;
        }

        WatchContent();
        Follow();
    }

    /// <summary>The page behind the edge can grow or shrink without any scrolling, for example with another account's day.</summary>
    private void WatchContent()
    {
        var content = (Scroller as ScrollView)?.Content;
        if (ReferenceEquals(content, _content)) return;
        if (_content is not null) _content.SizeChanged -= OnLayoutChanged;
        _content = content;
        if (_content is not null) _content.SizeChanged += OnLayoutChanged;
    }

    private void OnScrollerPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ScrollView.Content)) WatchContent();
        if (e.PropertyName is "Content" or "ContentSize" or "ItemsSource" or "IsVisible") OnLayoutChanged(sender, e);
    }

    private void OnPageScrolled(object? sender, ScrolledEventArgs e) => Follow();

    private void OnListScrolled(object? sender, ItemsViewScrolledEventArgs e)
    {
        _listOffset = e.VerticalOffset;
        Follow();
    }

    /// <summary>The platform settles its offset after the layout pass, so the edge is measured again on the next turn.</summary>
    private void OnLayoutChanged(object? sender, EventArgs e)
    {
        Follow();
        if (_isFollowQueued) return;
        _isFollowQueued = true;
        Dispatcher.Dispatch(() =>
        {
            _isFollowQueued = false;
            Follow();
        });
    }

    private void Follow()
    {
        if (Scroller is not { } scroller) return;
        var (offset, content, viewport) = Measure(scroller);
        Opacity = IsAtTop ? ScrollEdgeFadeRule.AtTop(offset, content, viewport) : ScrollEdgeFadeRule.AtBottom(offset, content, viewport);
    }

    /// <summary>Reads the platform's own numbers: the offset MAUI reports is the last scroll event, which can be older than
    /// the content on screen, and it ignores the inset a pull to refresh adds.</summary>
    private (double Offset, double Content, double Viewport) Measure(View scroller)
    {
#if IOS
        if (FindNative(scroller.Handler?.PlatformView as UIKit.UIView) is { } native)
        {
            var inset = native.AdjustedContentInset;
            return (native.ContentOffset.Y + inset.Top, native.ContentSize.Height + inset.Top + inset.Bottom, native.Bounds.Height);
        }
#endif
        return scroller is ScrollView page ? (page.ScrollY, page.ContentSize.Height, page.Height) : (_listOffset, 0d, scroller.Height);
    }

#if IOS
    private static UIKit.UIScrollView? FindNative(UIKit.UIView? view) => view switch
    {
        null => null,
        UIKit.UIScrollView scroll => scroll,
        _ => view.Subviews.Select(FindNative).FirstOrDefault(found => found is not null)
    };
#endif

    private void UpdateBackground()
    {
        if (Surface is not { } surface) return;
        Background = new LinearGradientBrush(
            [
                new GradientStop(IsAtTop ? surface : surface.WithAlpha(0f), 0f),
                new GradientStop(IsAtTop ? surface.WithAlpha(0f) : surface, 1f)
            ],
            new Point(0, 0), new Point(0, 1));
    }
}
