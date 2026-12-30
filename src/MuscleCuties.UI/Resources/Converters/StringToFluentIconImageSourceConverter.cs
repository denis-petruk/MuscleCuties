using MauiIcons.Core;
using MauiIcons.Fluent;
using Microsoft.Maui.Controls;

namespace MuscleCuties.UI.Resources.Converters;

/// <summary>Turns a stored glyph name into a tinted icon image, cached per glyph, colour key and theme.</summary>
public sealed class StringToFluentIconImageSourceConverter : IValueConverter
{
    // Cache key: (glyphName, parameterString, isDark)
    // Cleared on theme change by the static Application.RequestedThemeChanged handler below.
    private static readonly Dictionary<(string, string, bool), ImageSource> _cache = new();

    /// <summary>Registers the icon images the converter resolves.</summary>
    static StringToFluentIconImageSourceConverter()
    {
        AppThemeResources.RegisterCacheClearer(_cache.Clear);
    }

    /// <summary>Resolves the glyph and its tint and returns the rendered icon.</summary>
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var glyphName = value as string ?? string.Empty;
        // Drawn art keeps its own colours; only font icons are tinted.
        if (glyphName.EndsWith(".png", StringComparison.Ordinal))
            return ImageSource.FromFile(glyphName);

        var paramKey = parameter as string ?? string.Empty;
        var isDark = AppThemeResources.IsDark;
        var cacheKey = (glyphName, paramKey, isDark);

        if (_cache.TryGetValue(cacheKey, out var cached))
            return cached;

        var icon = ResolveIcon(glyphName);
        var color = ResolveColor(paramKey, isDark);
        var source = icon.ToImageSource(color, 24d);

        _cache[cacheKey] = source;
        return source;
    }

    /// <summary>Parses the glyph name, falling back to a question mark and logging the unknown name so the gap</summary>
    /// is visible during development.</summary>
    private static FluentIcons ResolveIcon(string glyphName)
    {
        if (!string.IsNullOrEmpty(glyphName) && Enum.TryParse<FluentIcons>(glyphName, out var parsedIcon))
            return parsedIcon;

        if (!string.IsNullOrWhiteSpace(glyphName))
            Trace.WriteLine("[Icons] Unknown Fluent icon.");

        return FluentIcons.QuestionCircle24;
    }

    /// <summary>Not supported: an icon image cannot become a glyph name.</summary>
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }

    /// <summary>Maps the tint parameter (contrast ink, accent, action, warning) to a theme colour; anything else uses the</summary>
    /// theme's primary text colour.</summary>
    private static Color ResolveColor(string? key, bool isDark)
    {
        var resourceKey = isDark ? "TextPrimaryDark" : "TextPrimary";

        if (string.Equals(key, "ContrastInk", StringComparison.OrdinalIgnoreCase))
            return AppThemeResources.GetColor("ContrastInk");

        if (string.Equals(key, "Accent", StringComparison.OrdinalIgnoreCase))
            return AppThemeResources.GetColor("Primary", "SecondaryDarkText", default);

        if (string.Equals(key, "Action", StringComparison.OrdinalIgnoreCase))
            return AppThemeResources.GetRequired<Color>("AdaptiveAction");

        if (string.Equals(key, "Warning", StringComparison.OrdinalIgnoreCase))
            return AppThemeResources.GetColor("WarningAccentLight", "WarningAccentDark", default);

        return AppThemeResources.GetColor(resourceKey);
    }
}
