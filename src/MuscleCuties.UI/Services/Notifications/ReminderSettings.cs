using MuscleCuties.UI.Services.Profile;

namespace MuscleCuties.UI.Services.Notifications;

/// <summary>What the person can be reminded about. Daily covers the check-in and cycle plan updates.</summary>
public enum ReminderKind { Daily, Water, Protein, Workout }

/// <summary>The device's reminder switches. All start off, except that Daily stays on where notifications were
/// already allowed, so earlier installs keep theirs.</summary>
public sealed class ReminderSettings(ILocalNotificationService notifications, IProtectedPhaseVisibilityStorage storage)
{
    /// <summary>What the person wants and what the system allows. Reminders run only with both.</summary>
    public async Task<(bool Wanted, bool Allowed)> ReadAsync(ReminderKind kind)
    {
        var allowed = await notifications.IsAllowedAsync();
        string? stored = null;
        try
        {
            stored = await storage.GetAsync(Key(kind));
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Reminders] Setting read failed ({ex.GetType().Name}).");
        }

        return (stored is null ? kind == ReminderKind.Daily && allowed : stored == "1", allowed);
    }

    /// <summary>Stores the choice. Turning on asks for permission, which the system prompts for only once.</summary>
    public async Task SetAsync(ReminderKind kind, bool enabled)
    {
        try
        {
            await storage.SetAsync(Key(kind), enabled ? "1" : "0");
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Reminders] Setting write failed ({ex.GetType().Name}).");
        }

        if (enabled)
            await notifications.RequestPermissionAsync();
    }

    private static string Key(ReminderKind kind) =>
        kind == ReminderKind.Daily ? "reminders.on" : $"reminders.on.{kind.ToString().ToLowerInvariant()}";
}
