#if IOS
using UIKit;
#endif

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>
/// Makes a tappable layout or label one VoiceOver button. The name comes from SemanticProperties.Description,
/// and a double tap reaches the element's own tap recognizer. Never set it on a view that holds another control.
/// </summary>
public static class AccessibleButton
{
    public static readonly BindableProperty IsButtonProperty = BindableProperty.CreateAttached(
        "IsButton", typeof(bool), typeof(AccessibleButton), false,
        propertyChanged: static (bindable, _, _) =>
        {
            var view = (View)bindable;
            view.HandlerChanged -= Apply;
            view.HandlerChanged += Apply;
            Apply(view, EventArgs.Empty);
        });

    public static bool GetIsButton(BindableObject view) => (bool)view.GetValue(IsButtonProperty);

    public static void SetIsButton(BindableObject view, bool value) => view.SetValue(IsButtonProperty, value);

    private static void Apply(object? sender, EventArgs e)
    {
#if IOS
        if (sender is not View view || view.Handler?.PlatformView is not UIView native)
            return;

        var isButton = GetIsButton(view);
        native.IsAccessibilityElement = isButton;
        native.AccessibilityTraits = isButton
            ? native.AccessibilityTraits | UIAccessibilityTrait.Button
            : native.AccessibilityTraits & ~UIAccessibilityTrait.Button;
#endif
    }
}
