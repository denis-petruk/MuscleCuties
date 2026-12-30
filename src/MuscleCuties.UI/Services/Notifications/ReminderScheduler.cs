using MuscleCuties.UI.Services.Localization;

namespace MuscleCuties.UI.Services.Notifications;

/// <summary>Makes the scheduled notifications match the reminder switches.</summary>
public sealed class ReminderScheduler(
    ReminderSettings settings,
    ILocalNotificationService notifications,
    Func<int, bool, Task> applyDaily,
    Func<Task<IReadOnlyList<TimeOnly>>> waterTimes,
    Func<Task<IReadOnlyList<DayOfWeek>>> workoutDays)
{
    private const int WaterId = 9100;
    private const int WaterSlots = 16;
    private const int ProteinId = 9200;
    private const int WorkoutId = 9300;
    private static readonly TimeOnly ProteinTime = new(20, 0);
    private static readonly TimeOnly WorkoutTime = new(17, 30);
    private static readonly TimeOnly[] DefaultWaterTimes = [new(11, 0), new(15, 0), new(19, 0)];

    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Schedules what is on and cancels what is off. A source that cannot be read keeps its alerts.</summary>
    public async Task ApplyAsync(int userId)
    {
        await _gate.WaitAsync();
        try
        {
            await RunAsync(async () => await applyDaily(userId, await IsOnAsync(ReminderKind.Daily)));
            await RunAsync(ApplyWaterAsync);
            await RunAsync(ApplyProteinAsync);
            await RunAsync(ApplyWorkoutAsync);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Removes everything, so a signed-out phone stays quiet.</summary>
    public async Task ClearAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await notifications.CancelAllAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> IsOnAsync(ReminderKind kind) => await settings.ReadAsync(kind) is (true, true);

    private async Task ApplyWaterAsync()
    {
        IReadOnlyList<TimeOnly> times = [];
        if (await IsOnAsync(ReminderKind.Water))
        {
            var saved = await waterTimes();
            times = saved.Count > 0 ? saved : DefaultWaterTimes;
        }

        for (var slot = 0; slot < WaterSlots; slot++)
        {
            await notifications.CancelAsync(WaterId + slot);
            if (slot < times.Count)
                await ScheduleAsync(WaterId + slot, "Reminder_Water", times[slot]);
        }
    }

    private async Task ApplyProteinAsync()
    {
        await notifications.CancelAsync(ProteinId);
        if (await IsOnAsync(ReminderKind.Protein))
            await ScheduleAsync(ProteinId, "Reminder_Protein", ProteinTime);
    }

    private async Task ApplyWorkoutAsync()
    {
        IReadOnlyList<DayOfWeek> days = await IsOnAsync(ReminderKind.Workout) ? await workoutDays() : [];
        foreach (var day in Enum.GetValues<DayOfWeek>())
        {
            await notifications.CancelAsync(WorkoutId + (int)day);
            if (days.Contains(day))
                await ScheduleAsync(WorkoutId + (int)day, "Reminder_Workout", WorkoutTime, day);
        }
    }

    private Task<bool> ScheduleAsync(int id, string key, TimeOnly time, DayOfWeek? day = null) =>
        notifications.ScheduleRepeatingAsync(
            id, UiTextCatalog.Get(key + "_Title"), UiTextCatalog.Get(key + "_Body"), time, day);

    private static async Task RunAsync(Func<Task> apply)
    {
        try
        {
            await apply();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Reminders] Scheduling failed ({ex.GetType().Name}).");
        }
    }
}
