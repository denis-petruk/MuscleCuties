namespace MuscleCuties.UI.Services.Notifications;

/// <summary>Platform notifications by numeric id: show now, schedule for later, or cancel, each reporting</summary>
/// whether it succeeded so the caller can avoid recording a marker for an undelivered alert.</summary>
public interface ILocalNotificationService
{
    Task<bool> ShowAsync(int notificationId, string title, string body);
    Task<bool> ScheduleAsync(int notificationId, string title, string body, DateTime scheduledAt);
    /// <summary>Repeats at this local time every day, or weekly when a day is given.</summary>
    Task<bool> ScheduleRepeatingAsync(int notificationId, string title, string body, TimeOnly time, DayOfWeek? day = null);
    Task CancelAsync(int notificationId);
    /// <summary>Removes every pending and delivered alert.</summary>
    Task CancelAllAsync();
    /// <summary>Whether alerts may be delivered. Never shows the system prompt.</summary>
    Task<bool> IsAllowedAsync();
    /// <summary>Shows the system prompt if it was never answered, and reports whether alerts are allowed.</summary>
    Task<bool> RequestPermissionAsync();
}
