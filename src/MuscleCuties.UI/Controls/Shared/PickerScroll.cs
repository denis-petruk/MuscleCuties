namespace MuscleCuties.UI.Controls.Shared;

/// <summary>Fits an opened options card to the visible part of the page and scrolls it into view.</summary>
internal static class PickerScroll
{
    private const double EdgeMargin = 12d;
    private const double FooterGap = 4d;
    private const double OptionsGap = 4d;
    private static readonly int[] OpenDelaysMilliseconds = [140, 520];
    private static readonly int[] CloseDelaysMilliseconds = [90, 320];
    private static readonly int[] ChangeDelaysMilliseconds = [60, 240, 520];

    /// <summary>Fits and scrolls the picker element into view after the card lays out.</summary>
    public static void BringIntoView(Element target, Func<bool> stillOpen)
    {
        var picker = target as ThemedPicker;
        if (picker is not null)
            FitOptions(picker);

        // The card grows the layout after IsVisible flips, and a collection header settles on a
        // later layout pass. A second pass corrects any position measured too early.
        foreach (var delay in OpenDelaysMilliseconds)
        {
            target.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(delay), () =>
            {
                if (!stillOpen())
                    return;

                if (picker is not null)
                    FitOptions(picker);

                if (FindUsableViewport(target, out var visibleHeight) is { } scroll)
                {
                    var targetHeight = picker is not null
                        ? FittedHeight(picker)
                        : target is VisualElement visual ? visual.Height : 0d;
                    ScrollIntoView(target, scroll, visibleHeight, targetHeight);
                    return;
                }

                ScrollNativeToCentre(target);
            });
        }
    }

    /// <summary>
    /// Keeps the field on screen after its card closes. Collection headers shrink after the card
    /// collapses and iOS resets the collection offset to the top; re-centring restores the context.
    /// </summary>
    public static void KeepInView(Element target)
    {
        if (HasScrollViewAncestor(target))
            return;

        foreach (var delay in CloseDelaysMilliseconds)
        {
            target.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(delay), () =>
            {
                if (target is VisualElement { Handler: null })
                    return;

                ScrollNativeToCentre(target, animated: false);
            });
        }
    }

    /// <summary>
    /// Re-anchors a control after surrounding content grows or shrinks. A collection header resize
    /// makes iOS reset the scroll offset to the top; restoring the anchor keeps the context in place.
    /// </summary>
    public static void KeepVisibleAfterChange(Element target)
    {
        foreach (var delay in ChangeDelaysMilliseconds)
        {
            target.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(delay), () =>
            {
                if (target is VisualElement { Handler: null })
                    return;

                if (FindUsableViewport(target, out _) is { } scroll)
                {
                    _ = scroll.ScrollToAsync(target, ScrollToPosition.Center, false);
                    return;
                }

                ScrollNativeToCentre(target, animated: false);
            });
        }
    }

    private static bool HasScrollViewAncestor(Element target)
    {
        Element? current = target.Parent;
        while (current is not null && current is not ScrollView)
            current = current.Parent;

        return current is ScrollView;
    }

    private static void ScrollNativeToCentre(Element target, bool animated = true)
    {
#if IOS
        if (target.Handler?.PlatformView is not UIKit.UIView view)
            return;

        UIKit.UIView? parent = view.Superview;
        while (parent is not null && parent is not UIKit.UIScrollView)
            parent = parent.Superview;

        if (parent is not UIKit.UIScrollView nativeScroll)
            return;

        nativeScroll.LayoutIfNeeded();
        var rect = view.ConvertRectToView(view.Bounds, nativeScroll);
        var maxOffset = Math.Max(0, nativeScroll.ContentSize.Height - nativeScroll.Bounds.Height);
        var desired = Math.Clamp(rect.Y + rect.Height / 2 - nativeScroll.Bounds.Height / 2, 0, maxOffset);
        nativeScroll.SetContentOffset(new CoreGraphics.CGPoint(nativeScroll.ContentOffset.X, desired), animated);
#endif
    }

    /// <summary>Limits the option list to its content, seven 44 pt rows, and the room above the footer.</summary>
    private static void FitOptions(ThemedPicker picker)
    {
        var maximum = AppThemeResources.GetDouble("PresentationPickerOptionsMaximumHeight");
        var minimum = AppThemeResources.GetDouble("PresentationMinimumTouchSize");
        var height = maximum;

        if (FindUsableViewport(picker, out var visibleHeight) is not null)
        {
            // Fit the list to the window above the footer; when all rows do not fit, the list
            // scrolls inside the card instead of running under the footer.
            var room = visibleHeight - picker.TriggerSurface.Height - OptionsGap - FooterGap;
            height = Math.Clamp(room, minimum, maximum);
        }

        picker.OptionsScrollView.MaximumHeightRequest = height;
    }

    /// <summary>The picker height after the fitted list height is applied, before the next layout pass.</summary>
    private static double FittedHeight(ThemedPicker picker)
    {
        var listHeight = picker.OptionsScrollView.MaximumHeightRequest;
        if (picker.OptionsScrollView.Content is VisualElement content && content.Height > 0)
            listHeight = Math.Min(listHeight, content.Height);

        return Math.Max(0d, picker.TriggerSurface.Height) + OptionsGap + Math.Max(0d, listHeight);
    }

    /// <summary>Finds the nearest scroll view and the height it shows; a pinned footer sits below it, not over it.</summary>
    private static ScrollView? FindUsableViewport(Element target, out double visibleHeight)
    {
        Element? current = target.Parent;
        while (current is not null && current is not ScrollView)
            current = current.Parent;

        if (current is not ScrollView scroll)
        {
            visibleHeight = 0d;
            return null;
        }

        visibleHeight = Math.Max(0d, scroll.Height);
        return visibleHeight > 0d ? scroll : null;
    }

    /// <summary>Moves the scroll view only when the control is hidden or would sit under the footer.</summary>
    private static void ScrollIntoView(Element target, ScrollView scroll, double visibleHeight, double targetHeight)
    {
        var targetTop = OffsetWithin(target, scroll);
        var currentOffset = scroll.ScrollY;

        var fullyVisible = targetTop >= currentOffset + EdgeMargin &&
                           targetTop + targetHeight <= currentOffset + visibleHeight - EdgeMargin;
        if (fullyVisible)
            return;

        double desiredOffset;
        if (targetHeight + EdgeMargin * 2 <= visibleHeight)
        {
            // Move only as far as needed: clear the footer when the bottom is hidden, otherwise the header.
            desiredOffset = targetTop + targetHeight + EdgeMargin > currentOffset + visibleHeight
                ? targetTop + targetHeight + EdgeMargin - visibleHeight
                : targetTop - EdgeMargin;
        }
        else if (targetHeight + FooterGap <= visibleHeight)
        {
            // Tall card: give it the full window so its bottom sits just above the footer.
            desiredOffset = targetTop + targetHeight + FooterGap - visibleHeight;
        }
        else
        {
            // Taller than the window: keep the field and the top of the card in view.
            desiredOffset = targetTop;
        }

        _ = scroll.ScrollToAsync(0d, Math.Max(0d, desiredOffset), true);
    }

    /// <summary>Adds the vertical offsets from the scroll content down to the target.</summary>
    private static double OffsetWithin(Element target, ScrollView scroll)
    {
        var y = 0d;
        Element? current = target;
        while (current is not null && !ReferenceEquals(current, scroll))
        {
            if (current is VisualElement visual)
                y += visual.Y;
            current = current.Parent;
        }
        return y;
    }
}
