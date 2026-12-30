namespace MuscleCuties.UI.Controls.Shared;

/// <summary>Shows a pinned bar only while it has something to do. It takes no room while hidden, fades in when it is
/// needed, and appears at once under Reduce Motion.</summary>
public static class SoftReveal
{
    private const uint FadeMilliseconds = 160;

    /// <summary>True while the bar is on screen.</summary>
    public static readonly BindableProperty IsShownProperty = BindableProperty.CreateAttached(
        "IsShown",
        typeof(bool),
        typeof(SoftReveal),
        true,
        propertyChanged: static (bindable, _, newValue) =>
        {
            if (bindable is VisualElement bar)
                Apply(bar, newValue is true);
        });

    /// <summary>Reads whether the bar is shown.</summary>
    public static bool GetIsShown(BindableObject bar) => (bool)bar.GetValue(IsShownProperty);

    /// <summary>Shows or hides the bar.</summary>
    public static void SetIsShown(BindableObject bar, bool value) => bar.SetValue(IsShownProperty, value);

    private static void Apply(VisualElement bar, bool shown)
    {
        bar.CancelAnimations();
        bar.IsVisible = shown;
        if (!shown)
            return;

        bar.Opacity = 1d;
        if (bar.Handler is not null)
            FadeIn(bar);

        // The bar takes its height from the scroller above it, so the field being typed in is brought back into view.
        bar.Dispatcher.Dispatch(() => KeepFocusedFieldInView(bar));
    }

    private static void FadeIn(VisualElement bar)
    {
        if (MotionSettings.ReduceMotion)
        {
            bar.Opacity = 1d;
            return;
        }

        bar.Opacity = 0d;
        _ = bar.FadeToAsync(1d, FadeMilliseconds, Easing.CubicOut);
    }

    private static void KeepFocusedFieldInView(VisualElement bar)
    {
        if (bar.Parent is not Layout page)
            return;

        foreach (var scroll in page.Children.OfType<ScrollView>())
        {
            if (scroll.GetVisualTreeDescendants().OfType<InputView>().FirstOrDefault(field => field.IsFocused) is { } field)
                _ = scroll.ScrollToAsync(field, ScrollToPosition.MakeVisible, false);
        }
    }
}
