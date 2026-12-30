namespace MuscleCuties.Core.Services;

/// <summary>The warm-up the app runs on start, so the first screen does not pay for it.</summary>
public interface IAppPreloadService
{
    DateTime LastLoadedDate { get; }
    /// <summary>Changes whenever saved data was invalidated, so a page built before that is not shown.</summary>
    int DataRevision => 0;
    Task PreloadAllAsync();
    Task PreloadDashboardAsync();
    /// <summary>Loads the dashboard, then warms every other screen in the background. Without a plan the training
    /// screens are left out, so an empty copy is never stored for them.</summary>
    Task PreloadRemainingAsync(bool hasPlan = true);
    /// <summary>Asks again for the screens whose last load failed, after the network came back. Does nothing before the
    /// first warm-up of a session.</summary>
    Task RetryAfterReconnectAsync();
    /// <summary>Stops the background warm-up. Called at sign-out.</summary>
    void CancelPreload();
    Task RefreshAllAsync();
    void InvalidateAll();
    /// <summary>Drops every meal planned for the previous diet and marks every screen stale.</summary>
    void NutritionSettingsSaved(string dietaryTags) => InvalidateAll();
    void InvalidateDashboard();
    void InvalidateWorkout();
}
