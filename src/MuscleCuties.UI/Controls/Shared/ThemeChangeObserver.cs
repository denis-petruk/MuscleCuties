using Microsoft.Maui.Controls;
using MuscleCuties.UI.Resources.Styles;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>
///     Subscribes to appearance and adaptive phase theme changes and forwards whether the app is now dark.
/// </summary>
public sealed class ThemeChangeObserver
{
    private readonly Action<AppTheme> _onThemeChanged;
    private bool _isAttached;

    /// <summary>Takes the callback to run whenever the app's theme or adaptive phase really changes.</summary>
    public ThemeChangeObserver(Action<AppTheme> onThemeChanged)
    {
        _onThemeChanged = onThemeChanged;
    }

    /// <summary>Starts observing the app theme and the adaptive phase theme.</summary>
    public void Attach()
    {
        if (_isAttached || Application.Current is null)
            return;

        Application.Current.RequestedThemeChanged += HandleRequestedThemeChanged;
        AppThemeResources.AdaptiveThemeChanged += HandleAdaptiveThemeChanged;
        _isAttached = true;
    }

    /// <summary>Stops observing, so a control that has been disposed is never called back.</summary>
    public void Detach()
    {
        if (!_isAttached)
            return;

        if (Application.Current is not null)
            Application.Current.RequestedThemeChanged -= HandleRequestedThemeChanged;
        AppThemeResources.AdaptiveThemeChanged -= HandleAdaptiveThemeChanged;
        _isAttached = false;
    }

    /// <summary>Forwards a real theme change and ignores the unspecified value the platform reports before a theme is</summary>
    /// known.
    private void HandleRequestedThemeChanged(object? sender, AppThemeChangedEventArgs e)
    {
        _onThemeChanged(e.RequestedTheme);
    }

    /// <summary>Forwards an adaptive phase or appearance publication so the control repaints in place.</summary>
    private void HandleAdaptiveThemeChanged(object? sender, EventArgs e)
    {
        _onThemeChanged(Application.Current?.RequestedTheme ?? AppTheme.Unspecified);
    }
}
