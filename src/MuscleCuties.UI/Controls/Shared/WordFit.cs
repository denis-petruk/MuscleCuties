#if IOS
using Foundation;
using UIKit;
#endif

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>
///     Keeps words whole. A label that is narrower than its longest word would break inside it
///     ("Приватност / ь"), so the font shrinks just enough for that word to fit. Text whose words
///     already fit keeps its style size.
/// </summary>
public static class WordFit
{
    private const double MinimumScale = 0.5;
    // The native label breaks a word that only just fits, so a word keeps this much room.
    private const double Room = 3;

    public static readonly BindableProperty IsEnabledProperty = BindableProperty.CreateAttached(
        "IsEnabled", typeof(bool), typeof(WordFit), false, propertyChanged: OnIsEnabledChanged);

    private static readonly BindableProperty StyleFontSizeProperty = BindableProperty.CreateAttached(
        "StyleFontSize", typeof(double), typeof(WordFit), 0d);

    public static bool GetIsEnabled(BindableObject target) => (bool)target.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(BindableObject target, bool value) => target.SetValue(IsEnabledProperty, value);

    /// <summary>The width of the longest word in the label's native font; zero before the label is on screen.</summary>
    public static double LongestWordWidth(Label label)
    {
        var longest = 0d;
#if IOS
        if (label.Handler?.PlatformView is not UILabel { Font: { } font })
            return longest;

        var attributes = new UIStringAttributes { Font = font, KerningAdjustment = (float)label.CharacterSpacing };
        foreach (var word in (label.Text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            using var native = new NSString(word);
            longest = Math.Max(longest, native.GetSizeUsingAttributes(attributes).Width);
        }
#endif
        return longest;
    }

    private static void OnIsEnabledChanged(BindableObject bindable, object oldValue, object newValue)
    {
        if (bindable is not Label label)
            return;

        label.SizeChanged -= OnSizeChanged;
        label.PropertyChanged -= OnTextChanged;
        if (newValue is not true)
            return;

        label.SizeChanged += OnSizeChanged;
        label.PropertyChanged += OnTextChanged;
    }

    private static void OnSizeChanged(object? sender, EventArgs args) => Fit((Label)sender!);

    private static void OnTextChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName != Label.TextProperty.PropertyName)
            return;

        var label = (Label)sender!;
        var styleSize = (double)label.GetValue(StyleFontSizeProperty);
        if (styleSize > 0)
            label.FontSize = styleSize;
        Fit(label);
    }

    private static void Fit(Label label)
    {
        var longest = LongestWordWidth(label);
        if (label.Width <= 0 || longest <= label.Width - Room)
            return;

        // A label sized to its own text is always this close and gets narrower with it, so it shrinks once at most.
        var hasShrunk = (double)label.GetValue(StyleFontSizeProperty) is > 0 and var original && label.FontSize < original;
        if (hasShrunk && longest <= label.Width)
            return;

        var styleSize = (double)label.GetValue(StyleFontSizeProperty);
        if (styleSize <= 0)
        {
            styleSize = label.FontSize;
            label.SetValue(StyleFontSizeProperty, styleSize);
        }

        var fitted = Math.Floor(label.FontSize * (label.Width - Room) / longest * 10) / 10;
        label.FontSize = Math.Max(styleSize * MinimumScale, fitted);
    }
}
