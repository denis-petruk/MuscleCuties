using System.Runtime.CompilerServices;
#if IOS
using Foundation;
using UIKit;
#endif

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>
/// Decorative artwork may yield its column to text at accessibility sizes. The text already carries
/// the meaning; the icon only reinforces it, while its fixed width can force a long Russian word to
/// break inside itself. Also owns the Dynamic Type classification shared by adaptive layouts.
/// </summary>
public static class AccessibilityDecoration
{
    public static readonly BindableProperty HideAtAccessibilitySizeProperty =
        BindableProperty.CreateAttached(
            "HideAtAccessibilitySize",
            typeof(bool),
            typeof(AccessibilityDecoration),
            false,
            propertyChanged: static (bindable, _, newValue) =>
            {
                if (bindable is VisualElement view)
                    Apply(view, newValue is true);
            });

    /// <summary>A whole alternative layout may replace its flatter twin at accessibility sizes.</summary>
    public static readonly BindableProperty ShowAtAccessibilitySizeProperty =
        BindableProperty.CreateAttached(
            "ShowAtAccessibilitySize",
            typeof(bool),
            typeof(AccessibilityDecoration),
            false,
            propertyChanged: static (bindable, _, newValue) =>
            {
                if (bindable is VisualElement view)
                    ApplyShow(view, newValue is true);
            });

#if IOS
    private static readonly NSString ContentSizeCategoryDidChange =
        new("UIContentSizeCategoryDidChangeNotification");
#endif

    private static readonly ConditionalWeakTable<VisualElement, Subscription> Subscriptions = new();

    /// <summary>True when the view hides at accessibility text sizes.</summary>
    public static bool GetHideAtAccessibilitySize(BindableObject view) =>
        (bool)view.GetValue(HideAtAccessibilitySizeProperty);

    /// <summary>Sets whether the view hides at accessibility text sizes.</summary>
    public static void SetHideAtAccessibilitySize(BindableObject view, bool value) =>
        view.SetValue(HideAtAccessibilitySizeProperty, value);

    /// <summary>True when the view shows only at accessibility text sizes.</summary>
    public static bool GetShowAtAccessibilitySize(BindableObject view) =>
        (bool)view.GetValue(ShowAtAccessibilitySizeProperty);

    /// <summary>Sets whether the view shows only at accessibility text sizes.</summary>
    public static void SetShowAtAccessibilitySize(BindableObject view, bool value) =>
        view.SetValue(ShowAtAccessibilitySizeProperty, value);

    /// <summary>Hides purely decorative elements from the screen reader (or shows them), so a reader does not announce</summary>
    /// shapes that carry no meaning.</summary>
    private static void Apply(VisualElement view, bool hide)
    {
        if (!hide)
        {
            if (Subscriptions.TryGetValue(view, out var existing))
            {
                Subscriptions.Remove(view);
                existing.Dispose();
            }

            view.IsVisible = true;
            return;
        }

        Update(view);
        Subscriptions.GetValue(view, static element => Subscribe(element, Update));
    }

    /// <summary>Turns a view on at accessibility sizes only, mirroring <see cref="Apply"/>.</summary>
    private static void ApplyShow(VisualElement view, bool show)
    {
        if (!show)
        {
            if (Subscriptions.TryGetValue(view, out var existing))
            {
                Subscriptions.Remove(view);
                existing.Dispose();
            }

            view.IsVisible = true;
            return;
        }

        UpdateShow(view);
        Subscriptions.GetValue(view, static element => Subscribe(element, UpdateShow));
    }

    /// <summary>Shows the view only when text size is not an accessibility size.</summary>
    private static void Update(VisualElement view) => view.IsVisible = !IsAccessibilityTextSize();

    /// <summary>Shows the view only at accessibility text sizes.</summary>
    private static void UpdateShow(VisualElement view) => view.IsVisible = IsAccessibilityTextSize();

    /// <summary>Whether the user has chosen a large accessibility text size, which layouts adapt to.</summary>
    internal static bool IsAccessibilityTextSize()
    {
        var category = CurrentContentSizeCategory();
        return category is not null && category.Contains("Accessibility", StringComparison.Ordinal);
    }

    /// <summary>Whether the reader chose XXL or larger, where the long metric labels stop fitting.</summary>
    internal static bool IsXXLOrLargerTextSize()
    {
        var category = CurrentContentSizeCategory();
        return category is not null &&
               !category.Contains("Accessibility", StringComparison.Ordinal) &&
               (category.Contains("XXL", StringComparison.Ordinal) ||
                category.Contains("ExtraExtraLarge", StringComparison.Ordinal));
    }

    /// <summary>Whether the reader chose the largest accessibility category, where the longest pair needs its own line.</summary>
    internal static bool IsLargestAccessibilityTextSize()
    {
        var category = CurrentContentSizeCategory();
        return category is not null &&
               category.Contains("Accessibility", StringComparison.Ordinal) &&
               (category.Contains("AccessibilityXXXL", StringComparison.Ordinal) ||
                category.Contains("AccessibilityExtraExtraExtraLarge", StringComparison.Ordinal));
    }

    private static string? CurrentContentSizeCategory()
    {
#if IOS
        return UIApplication.SharedApplication.PreferredContentSizeCategory?.ToString();
#else
        return null;
#endif
    }

    /// <summary>
    ///     Runs a callback after the reader changes the system text size, for layouts that choose a
    ///     different structure rather than toggling one view. Dispose the handle to stop it.
    /// </summary>
    internal static IDisposable SubscribeToTextSizeChanges(Action callback)
    {
#if IOS
        var observer = NSNotificationCenter.DefaultCenter.AddObserver(
            ContentSizeCategoryDidChange,
            _ => MainThread.BeginInvokeOnMainThread(callback));
        return new Subscription(observer);
#else
        return new Subscription();
#endif
    }

    /// <summary>Keeps a decoration's hidden state in step with the text-size setting, returning the handle that stops it.</summary>
    private static Subscription Subscribe(VisualElement view, Action<VisualElement> update)
    {
#if IOS
        var observer = NSNotificationCenter.DefaultCenter.AddObserver(
            ContentSizeCategoryDidChange,
            _ => MainThread.BeginInvokeOnMainThread(() => update(view)));
        return new Subscription(observer);
#else
        return new Subscription();
#endif
    }

    /// <summary>The handle that removes the text-size observer when the control goes away.</summary>
    private sealed class Subscription : IDisposable
    {
#if IOS
        private readonly NSObject? _observer;

        /// <summary>Wraps the platform observer so disposing really unregisters it.</summary>
        public Subscription(NSObject observer)
        {
            _observer = observer;
        }
#endif

        /// <summary>A handle with nothing to remove, for a control that needed no observer.</summary>
        public Subscription()
        {
        }

        /// <summary>Stops observing the system text-size notification.</summary>
        public void Dispose()
        {
#if IOS
            if (_observer is not null)
                NSNotificationCenter.DefaultCenter.RemoveObserver(_observer);
#endif
        }
    }
}
