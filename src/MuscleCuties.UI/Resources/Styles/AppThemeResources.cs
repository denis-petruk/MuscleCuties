using MauiIcons.Core;
using MauiIcons.Fluent;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using CyclePhaseDto = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;

namespace MuscleCuties.UI.Resources.Styles;

/// <summary>The resolved adaptive phase state. Kept for content bindings and privacy helpers; the
/// colour palette no longer depends on it.</summary>
public enum AdaptivePhaseState
{
    Neutral,
    Menstrual,
    Follicular,
    Ovulatory,
    Luteal
}

/// <summary>The appearance half of the token pair, independent of the cycle phase.</summary>
public enum AdaptiveAppearance
{
    Day,
    Dusk
}

/// <summary>The flat Bloom palette for one appearance. Every role is published together so no
/// surface mixes two appearances. Action, surface and edge alias the palette roles for pages that
/// have not adopted the role names yet.</summary>
public readonly record struct AdaptiveThemeTokens(
    AdaptiveAppearance Appearance,
    Color Canvas,
    Color Ink,
    Color Muted,
    Color Accent,
    Color OnAccent,
    Color Petal,
    Color Hairline,
    Color InputEdge,
    string AssetKey)
{
    /// <summary>Legacy alias for the accent role.</summary>
    public Color Action => Accent;

    /// <summary>Legacy alias for the flat canvas.</summary>
    public Color Surface => Canvas;

    /// <summary>Legacy alias for the on-accent role.</summary>
    public Color OnAction => OnAccent;

    /// <summary>Legacy alias for the hairline role.</summary>
    public Color Edge => Hairline;

    /// <summary>Legacy alias for the petal role.</summary>
    public Color Highlight => Petal;
}

/// <summary>The single door to the theme's colours and dimensions, so no control has to know a resource key's light and</summary>
/// dark pairs itself. One Day and one Dusk palette come from design.md#Tokens; the cycle phase never selects colour.
public static class AppThemeResources
{
    private static readonly AdaptiveThemeTokens[] Tokens =
    {
        CreateTokens(AdaptiveAppearance.Day, "#FFFAF6", "#422437", "#785864", "#982F55", "#FFFFFF", "#FBE6E7", "#EDDBD9", "#9E7D8A"),
        CreateTokens(AdaptiveAppearance.Dusk, "#362A3B", "#FFF4F0", "#D4B6C1", "#FFB3C9", "#362A3B", "#503447", "#574455", "#9A7F96")
    };

    private static readonly List<Action> CacheClearers = new();
    private static bool _themeHooked;
    private static Application? _publishedApp;
    private static bool _hasPublished;

    /// <summary>The token set currently published to the application resources.</summary>
    public static AdaptiveThemeTokens CurrentTokens { get; private set; } = Tokens[0];

    /// <summary>Raised on the UI thread after a new token set has been published, so caches clear and
    /// existing controls repaint without rebuilding navigation or discarding drafts.</summary>
    public static event EventHandler? AdaptiveThemeChanged;

    /// <summary>Whether the app is in dark mode right now, which is what picks the Day or Dusk palette.</summary>
    public static bool IsDark
    {
        get
        {
            var theme = Application.Current?.RequestedTheme ?? AppTheme.Unspecified;
            if (theme == AppTheme.Unspecified)
                theme = AppInfo.RequestedTheme;
            return theme == AppTheme.Dark;
        }
    }

    /// <summary>The theme's numeric resource for the key.</summary>
    public static double GetDouble(string key) => GetRequired<double>(key);

    /// <summary>The theme's thickness resource for the key.</summary>
    public static Thickness GetThickness(string key) => GetRequired<Thickness>(key);

    /// <summary>The theme's string resource for the key.</summary>
    public static string GetString(string key) => GetRequired<string>(key);

    /// <summary>A resource that must exist; a missing key is a programming error, not something to fall back from silently.</summary>
    public static T GetRequired<T>(string key)
    {
        if (Application.Current?.Resources.TryGetValue(key, out var value) == true && value is T resource)
            return resource;

        throw new InvalidOperationException($"Required app style resource '{key}' is missing or has an unexpected type.");
    }

    /// <summary>Registers a cache to be dropped when the theme changes, so a repaint never keeps serving
    /// the previous theme's colour.</summary>
    public static void RegisterCacheClearer(Action clear)
    {
        lock (CacheClearers)
        {
            if (!CacheClearers.Contains(clear))
                CacheClearers.Add(clear);
        }

        HookTheme();
    }

    /// <summary>The palette for an appearance. The cycle phase is not an input.</summary>
    public static AdaptiveThemeTokens GetAdaptiveTokens(AdaptiveAppearance appearance)
    {
        foreach (var tokens in Tokens)
        {
            if (tokens.Appearance == appearance)
                return tokens;
        }

        return Tokens[0];
    }

    /// <summary>Compatibility overload for callers that still hold a phase state; the state is ignored
    /// because colour follows only the appearance.</summary>
    public static AdaptiveThemeTokens GetAdaptiveTokens(AdaptivePhaseState state, AdaptiveAppearance appearance)
    {
        return GetAdaptiveTokens(appearance);
    }

    /// <summary>Publishes the complete palette to the application resources on the UI thread. Shared styles
    /// bind these keys live, so tabs, buttons, pages and open sheets repaint together.</summary>
    public static void ApplyAdaptiveTheme(AdaptiveThemeTokens tokens)
    {
        if (Application.Current is not { } app)
            return;

        if (_hasPublished && ReferenceEquals(_publishedApp, app) &&
            CurrentTokens.Appearance == tokens.Appearance &&
            string.Equals(CurrentTokens.AssetKey, tokens.AssetKey, StringComparison.Ordinal))
            return;

        HookTheme();
        CurrentTokens = tokens;
        _publishedApp = app;
        _hasPublished = true;

        var resources = app.Resources;
        resources["AdaptiveCanvas"] = tokens.Canvas;
        resources["AdaptiveInk"] = tokens.Ink;
        resources["AdaptiveMuted"] = tokens.Muted;
        resources["AdaptiveAccent"] = tokens.Accent;
        resources["AdaptiveOnAccent"] = tokens.OnAccent;
        resources["AdaptivePetal"] = tokens.Petal;
        resources["AdaptiveHairline"] = tokens.Hairline;
        resources["AdaptiveInputEdge"] = tokens.InputEdge;
        resources["AdaptiveAction"] = tokens.Accent;
        resources["AdaptiveSurface"] = tokens.Canvas;
        resources["AdaptiveOnAction"] = tokens.OnAccent;
        resources["AdaptiveEdge"] = tokens.Hairline;
        resources["AdaptiveHighlight"] = tokens.Petal;
        resources["AdaptiveAssetKey"] = tokens.AssetKey;
        resources["AdaptiveAccentBrush"] = new SolidColorBrush(tokens.Accent);
        resources["AdaptiveActionBrush"] = new SolidColorBrush(tokens.Accent);
        resources["AdaptiveInkBrush"] = new SolidColorBrush(tokens.Ink);
        resources["AdaptiveOnActionBrush"] = new SolidColorBrush(tokens.OnAccent);
        resources["AdaptiveOnAccentBrush"] = new SolidColorBrush(tokens.OnAccent);
        resources["AdaptiveBackIcon"] = FluentIcons.ArrowLeft24.ToImageSource(tokens.Accent, 24d);
        resources["AdaptiveCanvasBrush"] = new SolidColorBrush(tokens.Canvas);
        resources["AdaptiveSurfaceBrush"] = new SolidColorBrush(tokens.Canvas);
        resources["AdaptiveEdgeBrush"] = new SolidColorBrush(tokens.Hairline);
        resources["AdaptiveHairlineBrush"] = new SolidColorBrush(tokens.Hairline);
        resources["AdaptivePetalBrush"] = new SolidColorBrush(tokens.Petal);
        resources["AdaptiveHighlightBrush"] = new SolidColorBrush(tokens.Petal);
        resources["AdaptiveMutedBrush"] = new SolidColorBrush(tokens.Muted);
        resources["AdaptiveInputEdgeBrush"] = new SolidColorBrush(tokens.InputEdge);

        ClearRegisteredCaches();
        AdaptiveThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>The current flat surface brush, for controls that paint a surface outside a shared style.</summary>
    public static Brush GetAdaptiveSurfaceBrush() => new SolidColorBrush(CurrentTokens.Canvas);

    /// <summary>The current flat hairline brush.</summary>
    public static Brush GetAdaptiveEdgeBrush() => new SolidColorBrush(CurrentTokens.Hairline);

    /// <summary>The colour for the current theme from a light/dark pair, with a fallback for a key the theme is missing.</summary>
    public static Color GetColor(string lightKey, string darkKey, Color? fallback = null)
    {
        var theme = Application.Current?.RequestedTheme ?? AppTheme.Unspecified;
        return GetColor(theme, lightKey, darkKey, fallback);
    }

    /// <summary>The same choice made for an explicit theme rather than the current one, for previews and thumbnails.</summary>
    public static Color GetColor(AppTheme theme, string lightKey, string darkKey, Color? fallback = null)
    {
        var key = theme == AppTheme.Dark ? darkKey : lightKey;
        return GetColor(key, fallback);
    }

    /// <summary>The cycle key fill for a phase (B13, B14 only). Any other use falls back to the petal tint.
    /// Text on a phase key always uses the palette ink.</summary>
    public static Color GetCyclePhaseColor(CyclePhaseDto phase, bool textTone = false)
    {
        if (textTone)
            return CurrentTokens.Ink;

        var key = phase switch
        {
            CyclePhaseDto.Menstrual => "CycleKeyMenstrualFill",
            CyclePhaseDto.Follicular => "CycleKeyFollicularFill",
            CyclePhaseDto.Ovulatory => "CycleKeyOvulatoryFill",
            CyclePhaseDto.Luteal => "CycleKeyLutealFill",
            _ => null
        };
        return key is null ? CurrentTokens.Petal : GetColor(key, CurrentTokens.Petal);
    }

    /// <summary>The ink for a pale phase surface, readable in both appearances.</summary>
    public static Color GetCyclePhasePastelTextColor(CyclePhaseDto phase)
    {
        return CurrentTokens.Ink;
    }

    /// <summary>A colour by a single key, used where the theme already defines one value for both modes.</summary>
    public static Color GetColor(string key, Color? fallback = null)
    {
        if (Application.Current?.Resources.TryGetValue(key, out var value) == true)
        {
            if (value is Color color)
                return color;

            if (value is SolidColorBrush brush)
                return brush.Color;
        }

        return fallback ?? GetRequired<Color>("Transparent");
    }

    private static AdaptiveThemeTokens CreateTokens(
        AdaptiveAppearance appearance,
        string canvas,
        string ink,
        string muted,
        string accent,
        string onAccent,
        string petal,
        string hairline,
        string inputEdge)
    {
        return new AdaptiveThemeTokens(
            appearance,
            Color.FromArgb(canvas),
            Color.FromArgb(ink),
            Color.FromArgb(muted),
            Color.FromArgb(accent),
            Color.FromArgb(onAccent),
            Color.FromArgb(petal),
            Color.FromArgb(hairline),
            Color.FromArgb(inputEdge),
            "neutral");
    }

    private static void HookTheme()
    {
        if (_themeHooked || Application.Current is not { } app)
            return;

        app.RequestedThemeChanged += (_, _) => ClearRegisteredCaches();
        _themeHooked = true;
    }

    private static void ClearRegisteredCaches()
    {
        Action[] clearers;
        lock (CacheClearers)
            clearers = CacheClearers.ToArray();

        foreach (var clear in clearers)
        {
            try
            {
                clear();
            }
            catch
            {
                // A stale cache clearer must not stop the other subscribers from repainting.
            }
        }
    }
}
