using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Services.Auth;
using MuscleCuties.UI.Services.Dashboard;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.Services.Profile;
using MuscleCuties.UI.ViewModels.Profile;
using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Cycle.Contracts;
using MuscleCuties.UseCases.Features.Profile.Overview;
using MuscleCuties.UseCases.Features.Profile.WorkoutPreferences;
using MuscleCuties.UseCases.Features.Workout.Archive;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>P13 Bloom contracts: the You hero and rows come from the loaded overview, an account switch
/// clears the vault photo, and the history chart, trained total and streak come from the loaded archive.</summary>
public sealed class ProfileBloomWorkflowTests
{
    [Fact]
    public async Task You_hero_and_rows_use_the_loaded_overview_and_account_switch_clears_the_vault_photo()
    {
        var vm = new ProfileViewModel(new FakeProfile(Overview()), new NoopRefresh(), () => Task.CompletedTask);
        await vm.LoadDataCommand.ExecuteAsync(null);

        Assert.True(vm.HasProfileContent);
        Assert.Equal("Maya", vm.UserName);
        var memberSince = UiTextCatalog.Format("Profile_Bloom_MemberSinceFormat", "Jun 2026");
        Assert.Equal(UiTextCatalog.Format("Profile_Bloom_WorkoutsOneFormat", memberSince), vm.BloomHeroSubtitleText);
        Assert.Equal(UiTextCatalog.Get("Profile_Bloom_UnitsMetric"), vm.BloomUnitsDetailText);
        Assert.Equal(UiTextCatalog.Format("Profile_Bloom_AvailabilityFormat", 3), vm.BloomAvailabilityDetailText);
        Assert.Equal(UiTextCatalog.Get("Profile_Bloom_PrivacyVisible"), vm.BloomPrivacyDetailText);
        Assert.Equal(UiTextCatalog.Get("Profile_Bloom_PhotosDetail"), vm.BloomPhotosDetailText);
        Assert.Equal("photo.jpg", vm.LatestVaultPhotoPath);
        Assert.True(vm.HasVaultPhotos);

        vm.ResetForAccountChange();

        Assert.False(vm.HasProfileContent);
        Assert.False(vm.HasVaultPhotos);
        Assert.Equal(string.Empty, vm.LatestVaultPhotoPath);
        Assert.False(vm.HasProfileImage);
        Assert.Equal(0, vm.BloomAvailableWeekdayCount);
    }

    [Fact]
    public async Task Deleting_the_account_opens_the_deleted_sign_in_not_the_sign_out_one()
    {
        var signOuts = 0;
        var deletions = 0;
        var vm = new ProfileViewModel(new FakeProfile(Overview()), new NoopRefresh(),
            () => { signOuts++; return Task.CompletedTask; },
            navigateAfterDeletionAsync: _ => { deletions++; return Task.CompletedTask; });

        await vm.DeleteAccountAndDataCommand.ExecuteAsync(new ConfirmedAccountDeletion(Guid.NewGuid(), AccountSessionGate.Shared.Version));

        Assert.Equal((0, 1), (signOuts, deletions));
    }

    [Fact]
    public async Task You_says_hidden_only_when_the_setting_hides_it_not_when_the_cycle_is_unknown()
    {
        var harness = new AdaptivePhaseContextTests.Harness { UserId = 7 };
        var context = new AdaptivePhaseContext(harness, harness,
            new PhaseVisibilityStore(new AdaptivePhaseContextTests.FakeStorage()));
        var vm = new ProfileViewModel(new FakeProfile(Overview()), new NoopRefresh(), () => Task.CompletedTask,
            phaseContext: context);

        await context.RefreshAsync();
        Assert.False(context.HasKnownPhase);
        Assert.Equal(UiTextCatalog.Get("Profile_Bloom_PrivacyVisible"), vm.BloomPrivacyDetailText);

        Assert.True(await context.SetHiddenAsync(true));
        Assert.Equal(UiTextCatalog.Get("Profile_Bloom_PrivacyHidden"), vm.BloomPrivacyDetailText);
    }

    [Fact]
    public async Task History_chart_totals_and_streak_come_from_the_loaded_sessions()
    {
        var sessions = new List<WorkoutArchiveSummaryDto>
        {
            new(Guid.NewGuid(), "Full body", new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Local),
                null, 2700, 0, null, null, 4, []),
            new(Guid.NewGuid(), "Upper body", new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Local),
                null, 1200, 0, null, null, 4, []),
            new(Guid.NewGuid(), "Lower body", new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Local),
                null, 300, 0, null, null, 4, [])
        };
        var vm = new WorkoutHistoryViewModel(new HistoryFake(sessions));
        await vm.InitializeAsync();

        Assert.True(vm.ShowHistorySummary);
        Assert.True(vm.BloomHasChart);
        Assert.Equal(6, vm.BloomSparkPoints.Count);
        Assert.Equal(6, vm.BloomWeekLabels.Count);
        Assert.Equal(65, vm.BloomSparkPoints[5].WeightKg);
        Assert.Equal(5, vm.BloomSparkPoints[4].WeightKg);
        Assert.Equal(UiTextCatalog.Format("Workout_History_Bloom_HoursMinutesFormat", 1, 10), vm.BloomTotalTrainedText);
        Assert.Equal(UiTextCatalog.Format("Workout_History_Bloom_StreakWeeksManyFormat", 2), vm.BloomStreakWeeksText);

        vm.Deactivate();

        Assert.False(vm.BloomHasChart);
        Assert.Equal(UiTextCatalog.Get("Workout_History_Bloom_Unknown"), vm.BloomTotalTrainedText);
        Assert.Equal(UiTextCatalog.Get("Workout_History_Bloom_Unknown"), vm.BloomStreakWeeksText);
    }

    [Fact]
    public void Availability_accepts_one_to_seven_days_and_never_zero()
    {
        Assert.Equal(1, WorkoutPreferencesConstraints.MinimumAvailableWeekdays);
        Assert.Equal(7, WorkoutPreferencesConstraints.MaximumAvailableWeekdays);
        Assert.True(0 < WorkoutPreferencesConstraints.MinimumAvailableWeekdays);
    }

    private static ProfileOverviewDto Overview() => new(
        "maya@example.invalid", new DateTime(2026, 6, 1), "Maya", UserGoal.MaintainHealth, default,
        28, string.Empty, "Metric", "kg", "cm", 3, 1, 1, 1,
        CyclePhaseDto.Unknown, 1, null, 0, 2, "photo.jpg");

    private sealed class FakeProfile(ProfileOverviewDto overview) : IProfileOverviewUseCase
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

    private sealed class HistoryFake(IReadOnlyList<WorkoutArchiveSummaryDto> sessions) : IWorkoutArchiveUseCase
    {
        public Task<IReadOnlyList<HistoryMonthOptionDto>> GetAvailableHistoryMonthsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<HistoryMonthOptionDto>>([]);

        public Task<IReadOnlyList<WorkoutArchiveSummaryDto>> GetWorkoutHistoryAsync(int limit, int offset,
            CancellationToken ct = default) => Task.FromResult(sessions);

        public Task<IReadOnlyList<WorkoutArchiveSummaryDto>> GetWorkoutHistoryByMonthAsync(int year, int month,
            int limit = 100, int offset = 0, CancellationToken ct = default) => Task.FromResult(sessions);

        public Task<int> GetTotalSessionsCountAsync(CancellationToken ct = default) => Task.FromResult(sessions.Count);

        public Task<int> GetWorkoutHistoryCountByMonthAsync(int year, int month, CancellationToken ct = default) =>
            Task.FromResult(sessions.Count);

        public Task<WorkoutArchiveDetailDto> GetWorkoutSessionDetailAsync(Guid id, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task UpdateWorkoutSessionNotesAsync(Guid id, string notes, int? rpe, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task UpdateExerciseSetAsync(Guid id, double weightKg, int repsCompleted, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
