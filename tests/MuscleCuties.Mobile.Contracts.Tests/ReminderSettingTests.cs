using MuscleCuties.UI.Services.Notifications;
using MuscleCuties.UI.ViewModels.Profile;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

public sealed class ReminderSettingTests
{
    [Fact]
    public async Task PermissionIsAskedOnlyWhenASwitchTurnsOn_AndARefusalIsExplained()
    {
        var notifications = new FakeNotifications();
        var applied = 0;
        var model = new RemindersViewModel(
            new ReminderSettings(notifications, new PhotoLockTests.FakeStorage()),
            () => { applied++; return Task.CompletedTask; });
        var water = model.Items.Single(item => item.Kind == ReminderKind.Water);

        await model.RefreshAsync();
        Assert.All(model.Items, item => Assert.False(item.IsOn));
        Assert.Equal(0, notifications.Requests);

        await model.SetAsync(water, true);
        Assert.Equal(1, notifications.Requests);
        Assert.False(water.IsOn);
        Assert.True(model.IsBlocked);

        // Allowed later in the system settings.
        notifications.Allowed = true;
        applied = 0;
        await model.RefreshAsync();
        Assert.True(water.IsOn);
        Assert.False(model.IsBlocked);
        Assert.Equal(1, applied);
    }

    [Fact]
    public async Task OnlySwitchedOnRemindersAreScheduled_AndTurningOneOffRemovesIt()
    {
        var notifications = new FakeNotifications { Allowed = true };
        var settings = new ReminderSettings(notifications, new PhotoLockTests.FakeStorage());
        var scheduler = new ReminderScheduler(settings, notifications,
            (_, _) => Task.CompletedTask,
            () => Task.FromResult<IReadOnlyList<TimeOnly>>([]),
            () => Task.FromResult<IReadOnlyList<DayOfWeek>>([DayOfWeek.Monday, DayOfWeek.Friday]));
        await settings.SetAsync(ReminderKind.Water, true);
        await settings.SetAsync(ReminderKind.Workout, true);

        await scheduler.ApplyAsync(1);
        Assert.Equal(5, notifications.Pending.Count); // three default water times, two training days

        await settings.SetAsync(ReminderKind.Water, false);
        await scheduler.ApplyAsync(1);
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Friday], notifications.Pending.OrderBy(p => p.Key).Select(p => p.Value!.Value));
    }

    private sealed class FakeNotifications : ILocalNotificationService
    {
        public bool Allowed { get; set; }
        public int Requests { get; private set; }
        public Dictionary<int, DayOfWeek?> Pending { get; } = [];

        public Task<bool> ShowAsync(int notificationId, string title, string body) => Task.FromResult(Allowed);
        public Task<bool> ScheduleAsync(int notificationId, string title, string body, DateTime scheduledAt) =>
            Task.FromResult(Allowed);
        public Task<bool> ScheduleRepeatingAsync(int notificationId, string title, string body, TimeOnly time,
            DayOfWeek? day = null)
        {
            Pending[notificationId] = day;
            return Task.FromResult(true);
        }
        public Task CancelAsync(int notificationId) { Pending.Remove(notificationId); return Task.CompletedTask; }
        public Task CancelAllAsync() { Pending.Clear(); return Task.CompletedTask; }
        public Task<bool> IsAllowedAsync() => Task.FromResult(Allowed);
        public Task<bool> RequestPermissionAsync() { Requests++; return Task.FromResult(Allowed); }
    }
}
