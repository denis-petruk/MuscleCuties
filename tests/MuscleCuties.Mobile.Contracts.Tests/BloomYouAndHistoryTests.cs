using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.UI.Services.Formatting;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.Services.Profile;
using MuscleCuties.UI.ViewModels.Profile;
using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Cycle.Contracts;
using MuscleCuties.UseCases.Features.Profile.Overview;
using MuscleCuties.UseCases.Features.Workout.Archive;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>You rows show live values and speak what they show; history groups by month and draws a chart
/// only from a complete, unfiltered set of sessions covering more than one week.</summary>
public sealed class BloomYouAndHistoryTests
{
    [Fact]
    public async Task You_rows_show_the_saved_days_length_and_calorie_target()
    {
        var vm = await LoadProfileAsync(Overview() with
        {
            AvailableWeekdays = [6, 2, 4], SessionMinutes = 30, TargetCalories = 2210
        });

        var days = string.Join(", ", new[] { 22, 24, 26 }
            .Select(day => DisplayFormat.DayOfWeekShort(new DateTime(2026, 12, day))));
        Assert.Equal(UiTextCatalog.Format("Profile_Bloom_AvailabilityDaysLengthFormat", days, DisplayFormat.Minutes(30)),
            vm.BloomAvailabilityDetailText);
        Assert.Equal(UiTextCatalog.Format("Profile_Bloom_NutritionTargetFormat", DisplayFormat.Calories(2210)),
            vm.BloomNutritionDetailText);

        vm.ResetForAccountChange();

        // Nothing is known about the next account yet, so the rows say nothing instead of "none".
        Assert.Equal("\u00A0", vm.BloomAvailabilityDetailText);
        Assert.Equal("\u00A0", vm.BloomNutritionDetailText);
    }

    [Fact]
    public async Task You_rows_leave_out_values_that_are_not_known()
    {
        var vm = await LoadProfileAsync(Overview() with { AvailableWeekdays = [1] });

        Assert.Equal(DisplayFormat.DayOfWeekShort(new DateTime(2026, 12, 21)), vm.BloomAvailabilityDetailText);
        Assert.Equal(UiTextCatalog.Get("Profile_Bloom_NutritionDetail"), vm.BloomNutritionDetailText);
    }

    [Fact]
    public async Task You_rows_speak_the_title_and_detail_they_show()
    {
        var vm = await LoadProfileAsync(Overview());

        Assert.Equal(Spoken("Profile_Bloom_Units", vm.BloomUnitsDetailText), vm.BloomUnitsAccessibilityText);
        Assert.Equal(Spoken("Profile_Bloom_Availability", vm.BloomAvailabilityDetailText),
            vm.BloomAvailabilityAccessibilityText);
        Assert.Equal(Spoken("Profile_Bloom_Nutrition", vm.BloomNutritionDetailText), vm.BloomNutritionAccessibilityText);
        Assert.Equal(Spoken("Profile_Bloom_Privacy", vm.BloomPrivacyDetailText), vm.BloomPrivacyAccessibilityText);
        Assert.Equal(Spoken("Profile_Bloom_Photos", vm.BloomPhotosDetailText), vm.BloomPhotosAccessibilityText);
    }

    [Fact]
    public async Task History_rows_are_grouped_under_one_heading_per_month()
    {
        var vm = await LoadHistoryAsync([Session(2026, 12, 16), Session(2026, 12, 8), Session(2025, 11, 3)]);

        Assert.Equal([true, false, true], vm.Rows.Select(row => row.IsFirstInMonth));
        Assert.Equal([false, true, true], vm.Rows.Select(row => row.IsLastInMonth));
        Assert.Contains("2025", vm.Rows[2].MonthHeading);
        Assert.Equal("16", vm.Rows[0].Day);

        vm.Deactivate();

        Assert.Empty(vm.Rows);
    }

    [Fact]
    public async Task History_draws_no_chart_for_sessions_from_a_single_week()
    {
        var vm = await LoadHistoryAsync([Session(2026, 12, 16), Session(2026, 12, 15)]);

        Assert.True(vm.ShowHistorySummary);
        Assert.False(vm.BloomHasChart);
    }

    [Fact]
    public async Task History_draws_no_chart_or_totals_while_older_sessions_in_the_window_are_not_loaded()
    {
        var sessions = Enumerable.Range(0, 25)
            .Select(index => Session(new DateTime(2026, 12, 20, 10, 0, 0).AddDays(-index / 2d)))
            .ToList();
        var vm = await LoadHistoryAsync(sessions, total: 40);

        Assert.True(vm.HasMoreSessions);
        Assert.False(vm.BloomHasChart);
        // An unknown stat is absent, never a lone dash.
        Assert.False(vm.HasBloomTotalTrained);
        Assert.False(vm.HasBloomStreak);
        Assert.Empty(vm.BloomTotalTrainedText);
        Assert.Empty(vm.BloomStreakWeeksText);
    }

    private static string Spoken(string titleKey, string detail) =>
        UiTextCatalog.Format("Profile_Details_RowAccessibilityFormat", UiTextCatalog.Get(titleKey), detail);

    private static async Task<ProfileViewModel> LoadProfileAsync(ProfileOverviewDto overview)
    {
        var vm = new ProfileViewModel(new ProfileFake(overview), new NoopRefresh(), () => Task.CompletedTask);
        await vm.LoadDataCommand.ExecuteAsync(null);
        return vm;
    }

    private static async Task<WorkoutHistoryViewModel> LoadHistoryAsync(
        IReadOnlyList<WorkoutArchiveSummaryDto> sessions, int? total = null)
    {
        var vm = new WorkoutHistoryViewModel(new HistoryFake(sessions, total ?? sessions.Count));
        await vm.InitializeAsync();
        return vm;
    }

    private static WorkoutArchiveSummaryDto Session(int year, int month, int day) =>
        Session(new DateTime(year, month, day, 10, 0, 0));

    private static WorkoutArchiveSummaryDto Session(DateTime startedAt) =>
        new(Guid.NewGuid(), "Full body", DateTime.SpecifyKind(startedAt, DateTimeKind.Local),
            null, 1800, 0, null, null, 4, []);

    private static ProfileOverviewDto Overview() => new(
        "maya@example.invalid", new DateTime(2026, 6, 1), "Maya", UserGoal.MaintainHealth, default,
        28, string.Empty, "Metric", "kg", "cm", 1, 1, 1, 1,
        CyclePhaseDto.Unknown, 1, null, 0, 0, string.Empty);

    private sealed class ProfileFake(ProfileOverviewDto overview) : IProfileOverviewUseCase
    {
        public Task<ProfileOverviewDto> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(overview);
        public Task LogoutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<string?> UpdateProfileImageAsync(string? imagePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(imagePath);
        public Task<ProfilePurgeResult> PurgeCurrentAccountAsync(ConfirmedAccountDeletion confirmation, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProfilePurgeResult(true, true));
    }

    private sealed class NoopRefresh : IProfileRefreshNotifier
    {
        public void InvalidateAll() { }
        public void InvalidateWorkoutAndDashboard() { }
        public void InvalidateDashboard() { }
    }

    private sealed class HistoryFake(IReadOnlyList<WorkoutArchiveSummaryDto> sessions, int total)
        : IWorkoutArchiveUseCase
    {
        public Task<IReadOnlyList<HistoryMonthOptionDto>> GetAvailableHistoryMonthsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<HistoryMonthOptionDto>>([]);
        public Task<IReadOnlyList<WorkoutArchiveSummaryDto>> GetWorkoutHistoryAsync(int limit, int offset,
            CancellationToken ct = default) => Task.FromResult(sessions);
        public Task<IReadOnlyList<WorkoutArchiveSummaryDto>> GetWorkoutHistoryByMonthAsync(int year, int month,
            int limit = 100, int offset = 0, CancellationToken ct = default) => Task.FromResult(sessions);
        public Task<int> GetTotalSessionsCountAsync(CancellationToken ct = default) => Task.FromResult(total);
        public Task<int> GetWorkoutHistoryCountByMonthAsync(int year, int month, CancellationToken ct = default) =>
            Task.FromResult(total);
        public Task<WorkoutArchiveDetailDto> GetWorkoutSessionDetailAsync(Guid id, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task UpdateWorkoutSessionNotesAsync(Guid id, string notes, int? rpe, CancellationToken ct = default) =>
            Task.CompletedTask;
        public Task UpdateExerciseSetAsync(Guid id, double weightKg, int repsCompleted, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
