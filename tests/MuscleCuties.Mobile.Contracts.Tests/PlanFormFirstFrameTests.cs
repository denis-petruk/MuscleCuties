using MuscleCuties.UI.Services.Workout;
using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>The plan form before any server answer.</summary>
public sealed class PlanFormFirstFrameTests
{
    private static readonly Guid Account = Guid.NewGuid();

    private static StrengthPlanGenerationViewModel Open(TestSnapshotCache cache, Guid account,
        Func<Task>? back = null, IWorkoutAccountCalendarClient? calendar = null) => new(
        null!, null!, null!, null!, back ?? (() => Task.CompletedTask), () => Task.CompletedTask, () => Task.CompletedTask,
        formScreen: new CachedScreen<StrengthPlanFormCopy>(cache, TimeProvider.System, "plan-form", 1),
        accountIdProvider: _ => Task.FromResult<Guid?>(account), hasPlanOnTrain: true, accountCalendar: calendar);

    [Fact]
    public void The_style_row_and_voiceover_follow_the_explicit_preview_choice()
    {
        var form = Open(new TestSnapshotCache(), Account);
        form.SelectedActivity = new(WorkoutActivityDto.GeneralStrength, "General");
        var changes = new List<string?>();
        form.PropertyChanged += (_, change) => changes.Add(change.PropertyName);

        form.SelectedFittingStrengthStyle = new(WorkoutActivityDto.HighVolumeStrength, "High volume");

        Assert.Equal("High volume", form.StrengthStyleText);
        Assert.Contains("High volume", form.StrengthStyleSpokenText);
        Assert.Contains(nameof(form.StrengthStyleText), changes);
        Assert.Contains(nameof(form.StrengthStyleSpokenText), changes);
        form.SelectedFittingStrengthStyle = null;
        Assert.Equal("General", form.StrengthStyleText);
    }

    [Fact]
    public async Task The_saved_copy_fills_the_form_and_lets_her_preview_at_once()
    {
        var cache = new TestSnapshotCache();
        await cache.SaveScreenSnapshotAsync(Account, new ScreenSnapshotKey("plan-form", null, null, 1),
            new StrengthPlanFormCopy([(int)WorkoutActivityDto.GeneralStrength], [1, 3, 5],
                [DateOnly.FromDateTime(DateTime.Now)], true), DateTimeOffset.UtcNow, 0);

        var form = Open(cache, Account);
        Assert.True(form.HasSavedAvailability);
        Assert.Equal(WorkoutActivityDto.GeneralStrength, form.SelectedActivity?.Activity);
        Assert.Equal(1, form.RecentTrainingWeeks[0].Count);
        Assert.True(form.ShowsReplacementDisclosure);
        Assert.True(form.CreateProposalCommand.CanExecute(null));
    }

    [Fact]
    public void Without_a_copy_or_for_another_account_every_row_and_the_footer_keep_their_place()
    {
        var form = Open(new TestSnapshotCache(), Account);
        Assert.True(form.ShowsAvailability && form.ShowsStrengthStyle && form.ShowsReplacementDisclosure);
        Assert.NotEmpty(form.SavedAvailabilityDaysText);
        Assert.NotEmpty(form.StrengthStyleText);
        Assert.NotEmpty(form.RecentTrainingSummary);
        Assert.NotEmpty(form.RecentTrainingWeeks);
        Assert.False(form.IsPageLoading || form.HasStatusMessage);
    }

    /// <summary>With nothing in the last four weeks the row says so once; four zeros under it would only repeat it.</summary>
    [Theory]
    [InlineData(1, true, "Workout_Generation_RecentHistorySummary")]
    [InlineData(60, false, "Workout_Generation_NoRecentWorkoutHistory")]
    public async Task The_four_weeks_are_listed_only_when_one_has_a_session(int daysAgo, bool listed, string summary)
    {
        var cache = new TestSnapshotCache();
        await cache.SaveScreenSnapshotAsync(Account, new ScreenSnapshotKey("plan-form", null, null, 1),
            new StrengthPlanFormCopy([(int)WorkoutActivityDto.GeneralStrength], [1, 3, 5],
                [DateOnly.FromDateTime(DateTime.Now).AddDays(-daysAgo)], true), DateTimeOffset.UtcNow, 0);

        var form = Open(cache, Account);
        Assert.Equal(listed, form.HasRecentTraining);
        Assert.StartsWith(summary, form.RecentTrainingSummary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Back_leaves_the_form_even_while_it_still_loads()
    {
        var left = 0;
        var calendar = new SlowCalendar();
        var form = Open(new TestSnapshotCache(), Account, () => { left++; return Task.CompletedTask; }, calendar);
        var loading = form.LoadCommand.ExecuteAsync(null);
        Assert.True(form.IsBusy);

        await form.BackCommand.ExecuteAsync(null);

        Assert.Equal(1, left);
        calendar.Answer.SetException(new HttpRequestException("offline"));
        await loading;
    }

    private sealed class SlowCalendar : IWorkoutAccountCalendarClient
    {
        public TaskCompletionSource Answer { get; } = new();
        public Task UpdateForegroundTimeZoneAsync(CancellationToken cancellationToken = default) => Answer.Task;
    }
}
