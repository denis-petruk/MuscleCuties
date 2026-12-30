namespace MuscleCuties.UI.Controls.Shared;

/// <summary>
/// A transparent button placed over a card-style surface. The card keeps its visual treatment, while
/// VoiceOver gets a real button with a label and hint instead of an unnamed generic container.
/// </summary>
public sealed class CardTapTarget : Button
{
    /// <summary>Optional native disclosure state; ordinary card actions do not opt in.</summary>
    public static readonly BindableProperty IsDisclosureExpandedProperty = BindableProperty.Create(
        nameof(IsDisclosureExpanded), typeof(bool?), typeof(CardTapTarget), default(bool?),
        propertyChanged: static (view, _, _) => ((CardTapTarget)view).ApplyDisclosureState());

    public bool? IsDisclosureExpanded
    {
        get => (bool?)GetValue(IsDisclosureExpandedProperty);
        set => SetValue(IsDisclosureExpandedProperty, value);
    }

    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        ApplyDisclosureState();
    }

    private void ApplyDisclosureState()
    {
#if IOS
        if (IsDisclosureExpanded is { } expanded && Handler?.PlatformView is UIKit.UIView button)
            button.AccessibilityExpandedStatus = expanded
                ? UIKit.UIAccessibilityExpandedStatus.Expanded
                : UIKit.UIAccessibilityExpandedStatus.Collapsed;
#endif
    }

    /// <summary>Makes a card's whole surface pressable while leaving its inner controls able to take their own taps.</summary>
    public CardTapTarget()
    {
        Text = string.Empty;
        BackgroundColor = Colors.Transparent;
        BorderWidth = 0;
        Padding = 0;
        MinimumHeightRequest = 0;
        MinimumWidthRequest = 0;
        HorizontalOptions = LayoutOptions.Fill;
        VerticalOptions = LayoutOptions.Fill;
    }
}
