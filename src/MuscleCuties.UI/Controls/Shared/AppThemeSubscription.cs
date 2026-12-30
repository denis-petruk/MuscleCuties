using MuscleCuties.UI.Resources.Styles;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>
///     Owns the app theme subscription a control needs when it re-renders on a theme or adaptive phase change. Attach
///     and detach are idempotent so a control never has to track whether it is currently subscribed.
/// </summary>
public sealed class AppThemeSubscription(Action onThemeChanged)
{
    private bool _isSubscribed;

    /// <summary>Starts following the app theme and adaptive phase theme so the owner can repaint when either changes.</summary>
    public void Attach()
    {
        if (_isSubscribed || Application.Current is not { } app)
            return;

        app.RequestedThemeChanged += HandleThemeChanged;
        AppThemeResources.AdaptiveThemeChanged += HandleAdaptiveThemeChanged;
        _isSubscribed = true;
    }

    /// <summary>Stops following the theme, so a control that has left the tree is not repainted into it.</summary>
    public void Detach()
    {
        if (!_isSubscribed)
            return;

        if (Application.Current is { } app)
            app.RequestedThemeChanged -= HandleThemeChanged;
        AppThemeResources.AdaptiveThemeChanged -= HandleAdaptiveThemeChanged;
        _isSubscribed = false;
    }

    /// <summary>Runs the subscription's callback when the appearance changes.</summary>
    private void HandleThemeChanged(object? sender, AppThemeChangedEventArgs e) => onThemeChanged();

    /// <summary>Runs the subscription's callback when the adaptive phase or appearance is published.</summary>
    private void HandleAdaptiveThemeChanged(object? sender, EventArgs e) => onThemeChanged();
}
