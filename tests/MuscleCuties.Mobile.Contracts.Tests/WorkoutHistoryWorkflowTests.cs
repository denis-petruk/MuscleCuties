using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Workout.Archive;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

public sealed class WorkoutHistoryWorkflowTests
{
    [Fact]
    public async Task FirstEntryIsNotShownForOneResultInsideAMonthOrAfterLeaving()
    {
        var vm = new WorkoutHistoryViewModel(new ArchiveFake(Guid.NewGuid()));
        await vm.InitializeAsync();
        Assert.True(vm.IsFirstEntry);
        Assert.False(vm.ShowHistorySummary);
        await vm.SelectMonthAsync(new(2026, 12, "December"));
        Assert.False(vm.IsFirstEntry);
        Assert.True(vm.ShowHistorySummary);
        await vm.ShowAllMonthsAsync();
        Assert.True(vm.IsFirstEntry);
        vm.Deactivate();
        Assert.False(vm.IsFirstEntry);
        Assert.False(vm.ShowHistorySummary);
    }

    [Fact]
    public async Task ShortSessionDetailShowsUnderOneMinuteInsteadOfZero()
    {
        var viewModel = new WorkoutHistoryViewModel(new ArchiveFake(Guid.NewGuid()));
        await viewModel.InitializeAsync();
        var session = Assert.Single(viewModel.Sessions);
        Assert.Equal(30, session.TotalDurationSeconds);

        await viewModel.OpenSessionDetailAsync(session);
        Assert.Equal(30, viewModel.SelectedSessionDetail?.TotalDurationSeconds);
        // Time is all this record has: no volume, distance or effort tile stands empty beside it.
        var labels = viewModel.DetailMetrics.Select(metric => metric.Label).ToList();
        Assert.DoesNotContain(UiTextCatalog.Get("Workout_History_VolumeHeader"), labels);
        Assert.DoesNotContain(UiTextCatalog.Get("Workout_Session_SummaryEffortHeader"), labels);
        Assert.Single(labels);
        Assert.Equal([Time(UiTextCatalog.Get("Workout_History_DurationUnderMinute"))], viewModel.DetailMetrics);
    }

    private static WorkoutMetric Time(string value) => new(value, UiTextCatalog.Get("Workout_History_DurationHeader"));

    private static WorkoutArchiveDetailDto Detail(Guid id, params WorkoutExerciseSetDto[] sets) =>
        new(id, "Lower body", DateTime.UtcNow, DateTime.UtcNow, 1680, sets.Sum(set => set.WeightKg * set.RepsCompleted),
            null, null, sets, "recordedSets");

    private static WorkoutExerciseSetDto Set(Guid id, int number, double kg, int reps, bool warmup = false) =>
        new(Guid.NewGuid(), id, "42", "Hack squat", number, kg, reps, null, warmup, 90);

    [Fact]
    public async Task Detail_tiles_show_every_known_value_and_leave_out_the_rest()
    {
        var sessionId = Guid.NewGuid();
        var archive = new ArchiveFake(sessionId)
        {
            DetailOverride = Detail(sessionId, Set(sessionId, 1, 40, 8)) with { RpeRating = 6, DistanceKm = 2.5m }
        };
        var viewModel = new WorkoutHistoryViewModel(archive);
        await viewModel.InitializeAsync(sessionId);

        Assert.Equal(
        [
            Time(UiTextCatalog.Format("Workout_History_DurationValueFormat", 28)),
            new(UiTextCatalog.Format("Workout_History_ValueKgFormat", "320"), UiTextCatalog.Get("Workout_History_VolumeHeader")),
            new(UiTextCatalog.Format("Workout_History_DistanceFormat", 2.5m), UiTextCatalog.Get("Workout_History_DistanceHeader")),
            new(UiTextCatalog.Format("Workout_Session_SummaryEffortFormat", 6), UiTextCatalog.Get("Workout_Session_SummaryEffortHeader"))
        ], viewModel.DetailMetrics);

        archive.DetailOverride = Detail(sessionId) with { TotalDurationSeconds = 0, DetailKind = "noSetDetails" };
        await viewModel.OpenSessionDetailAsync(viewModel.Sessions[0]);
        Assert.Empty(viewModel.DetailMetrics);
        Assert.False(viewModel.HasExerciseGroups);
        Assert.Empty(viewModel.DetailNote);
    }

    [Fact]
    public async Task Sets_read_as_one_line_and_only_working_sets_are_numbered()
    {
        var sessionId = Guid.NewGuid();
        var archive = new ArchiveFake(sessionId)
        {
            DetailOverride = Detail(sessionId, Set(sessionId, 1, 20, 10, warmup: true), Set(sessionId, 2, 40, 8),
                Set(sessionId, 3, 0, 1))
        };
        var viewModel = new WorkoutHistoryViewModel(archive);
        await viewModel.InitializeAsync(sessionId);

        var group = Assert.Single(viewModel.ExerciseGroups);
        Assert.True(viewModel.HasExerciseGroups);
        Assert.Equal(
        [
            (UiTextCatalog.Get("Workout_History_WarmupSet"), UiTextCatalog.Format("Workout_Bloom_ReviewSetValueFormat", "20", 10)),
            (UiTextCatalog.Format("Workout_Bloom_ReviewSetFormat", 1), UiTextCatalog.Format("Workout_Bloom_ReviewSetValueFormat", "40", 8)),
            (UiTextCatalog.Format("Workout_Bloom_ReviewSetFormat", 2), UiTextCatalog.FormatPlural("Workout_Session_Reps", 1))
        ], group.EditableSets.Select(set => (set.SetLabel, set.ValueText)));
        Assert.Contains(UiTextCatalog.FormatPlural("Workout_History_Sets", 2), group.VolumeSummary);
    }

    [Fact]
    public async Task Save_is_offered_only_while_notes_or_effort_differ_from_the_record()
    {
        var sessionId = Guid.NewGuid();
        var archive = new ArchiveFake(sessionId)
        {
            DetailOverride = Detail(sessionId, Set(sessionId, 1, 40, 8)) with { Notes = "Slow tempo", RpeRating = 6 }
        };
        var viewModel = new WorkoutHistoryViewModel(archive);
        Assert.False(viewModel.HasDetailChanges);
        await viewModel.InitializeAsync(sessionId);
        Assert.False(viewModel.HasDetailChanges);

        viewModel.EditingNotes = "Slow tempo ";
        Assert.False(viewModel.HasDetailChanges);
        viewModel.EditingNotes = "Next time 42 kg";
        Assert.True(viewModel.HasDetailChanges);
        viewModel.EditingNotes = "Slow tempo";
        viewModel.EditingRpeText = string.Empty;
        Assert.True(viewModel.HasDetailChanges);
        // A number out of range is still a change, so Save stays there to explain it.
        viewModel.EditingRpeText = "11";
        await viewModel.SaveSessionNotesAsync();
        Assert.Empty(archive.NoteUpdates);
        Assert.NotEmpty(viewModel.RpeValidationError);
        Assert.True(viewModel.HasDetailChanges);

        viewModel.EditingRpeText = "8";
        await viewModel.SaveSessionNotesAsync();
        Assert.Equal((sessionId, "Slow tempo", (int?)8), Assert.Single(archive.NoteUpdates));
        Assert.False(viewModel.HasDetailChanges);
        Assert.Contains(viewModel.DetailMetrics,
            metric => metric.Value == UiTextCatalog.Format("Workout_Session_SummaryEffortFormat", 8));

        viewModel.EditingNotes = "Unsaved";
        viewModel.CloseSessionDetailCommand.Execute(null);
        Assert.False(viewModel.HasDetailChanges);
    }

    [Fact]
    public async Task A_set_correction_that_was_not_stored_is_never_shown_as_the_record()
    {
        var sessionId = Guid.NewGuid();
        var archive = new ArchiveFake(sessionId)
        {
            DetailOverride = Detail(sessionId, Set(sessionId, 1, 40, 8)),
            FailNextSetUpdate = true
        };
        var viewModel = new WorkoutHistoryViewModel(archive);
        await viewModel.InitializeAsync(sessionId);
        var set = viewModel.ExerciseGroups[0].EditableSets[0];
        var recorded = set.ValueText;
        set.BeginEditCommand.Execute(null);
        set.WeightInput = "45";

        await viewModel.SaveSetEditAsync(set);
        Assert.True(set.IsEditing);
        Assert.Equal("45", set.WeightInput);
        Assert.Equal(recorded, set.ValueText);
        set.CancelEditCommand.Execute(null);
        Assert.Equal("40", set.WeightInput);

        set.BeginEditCommand.Execute(null);
        set.WeightInput = "45";
        await viewModel.SaveSetEditAsync(set);
        Assert.Equal(UiTextCatalog.Format("Workout_Bloom_ReviewSetValueFormat", "45", 8), set.ValueText);
        Assert.Contains(viewModel.DetailMetrics,
            metric => metric.Value == UiTextCatalog.Format("Workout_History_ValueKgFormat", "360"));
    }

    [Theory]
    [InlineData(0, 0, "")]
    [InlineData(0, 2, "Workout_History_Sets:2")]
    [InlineData(120, 0, "Workout_History_DurationValueFormat:2")]
    [InlineData(120, 2, "Workout_History_DurationValueFormat:2 · Workout_History_Sets:2")]
    public void A_history_row_names_only_what_was_recorded(int seconds, int sets, string expected)
    {
        var row = new HistoryRow(new WorkoutArchiveSummaryDto(Guid.NewGuid(), "Synthetic", DateTime.UtcNow, null, seconds,
            0, null, null, sets, [], "recordedSets"), true, true);
        Assert.Equal(expected, row.Support);
    }

    [Fact]
    public async Task DeepLinkedSessionSurvivesListAndDetailFailuresAndCanBeRetried()
    {
        var sessionId = Guid.NewGuid();
        var archive = new ArchiveFake(sessionId) { FailNextMonths = true, FailNextDetail = true };
        var viewModel = new WorkoutHistoryViewModel(archive);

        await viewModel.InitializeAsync(sessionId);
        Assert.True(viewModel.ShowInitialLoadError);
        Assert.Equal(0, archive.DetailCalls);

        await viewModel.RetryAsync();
        Assert.True(viewModel.ShowInitialLoadError);
        Assert.False(viewModel.ShowFooterLoadError);
        Assert.Single(viewModel.Sessions);
        Assert.Equal(1, archive.DetailCalls);

        await viewModel.RetryAsync();
        Assert.False(viewModel.IsError);
        Assert.True(viewModel.IsDetailSheetVisible);
        Assert.Equal(sessionId, viewModel.SelectedSessionDetail?.Id);
        Assert.Equal(2, archive.DetailCalls);
    }

    [Fact]
    public async Task NewerRefreshOpensPendingSessionAndOldLoadCannotReplaceIt()
    {
        var sessionId = Guid.NewGuid();
        var archive = new ArchiveFake(sessionId);
        var firstMonths = new TaskCompletionSource<IReadOnlyList<HistoryMonthOptionDto>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        archive.FirstMonths = firstMonths;
        var viewModel = new WorkoutHistoryViewModel(archive);

        var initial = viewModel.InitializeAsync(sessionId);
        Assert.Equal(1, archive.MonthCalls);
        await viewModel.LoadHistoryAsync();
        Assert.True(viewModel.IsDetailSheetVisible);
        firstMonths.SetResult([]);
        await initial;

        Assert.Equal(sessionId, viewModel.SelectedSessionDetail?.Id);
        Assert.Equal(1, archive.DetailCalls);
        Assert.Single(viewModel.Sessions);
    }

    [Fact]
    public async Task LeavingDuringLoadDoesNotRestoreHistoryOrOpenDetail()
    {
        var sessionId = Guid.NewGuid();
        var archive = new ArchiveFake(sessionId);
        var firstMonths = new TaskCompletionSource<IReadOnlyList<HistoryMonthOptionDto>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        archive.FirstMonths = firstMonths;
        var viewModel = new WorkoutHistoryViewModel(archive);

        var initial = viewModel.InitializeAsync(sessionId);
        viewModel.Deactivate();
        firstMonths.SetResult([]);
        await initial;

        Assert.False(viewModel.HasLoadedHistory);
        Assert.False(viewModel.IsDetailSheetVisible);
        Assert.Empty(viewModel.Sessions);
        Assert.Equal(0, archive.DetailCalls);
    }

    [Fact]
    public async Task ClosingLoadingDetailDoesNotReopenItWhenItsResponseArrives()
    {
        var sessionId = Guid.NewGuid();
        var pending = new TaskCompletionSource<WorkoutArchiveDetailDto>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var archive = new ArchiveFake(sessionId) { PendingDetail = pending };
        var viewModel = new WorkoutHistoryViewModel(archive);

        await viewModel.InitializeAsync();
        var opening = viewModel.OpenSessionDetailAsync(Assert.Single(viewModel.Sessions));
        Assert.True(viewModel.IsDetailSheetVisible);
        Assert.True(viewModel.IsLoadingDetail);
        Assert.False(viewModel.IsDetailLoaded);

        viewModel.CloseSessionDetailCommand.Execute(null);
        Assert.False(viewModel.IsDetailSheetVisible);
        Assert.False(viewModel.IsLoadingDetail);

        pending.SetResult(new WorkoutArchiveDetailDto(sessionId, "Synthetic", DateTime.UtcNow,
            DateTime.UtcNow, 30, 0, null, null, []));
        await opening;

        Assert.False(viewModel.IsDetailSheetVisible);
        Assert.False(viewModel.IsDetailLoaded);
        Assert.Equal(1, archive.DetailCalls);
        Assert.Single(viewModel.Sessions);
    }

    [Fact]
    public async Task Saved_summary_and_archived_detail_match_by_id_with_notes_and_set_edits()
    {
        var sessionId = Guid.NewGuid();
        var archive = new ArchiveFake(sessionId)
        {
            DetailOverride = new WorkoutArchiveDetailDto(sessionId, "Lower body", DateTime.UtcNow, DateTime.UtcNow,
                1680, 820, "Felt steady", 6,
                [
                    new(Guid.NewGuid(), sessionId, "42", "Hack squat", 1, 20, 10, null, false, 90),
                    new(Guid.NewGuid(), sessionId, "42", "Hack squat", 2, 22.5, 8, null, false, 90)
                ])
        };
        var viewModel = new WorkoutHistoryViewModel(archive);
        await viewModel.InitializeAsync(sessionId);
        Assert.True(viewModel.IsDetailSheetVisible);
        var detail = viewModel.SelectedSessionDetail;
        Assert.NotNull(detail);
        Assert.Equal(sessionId, detail!.Id);
        Assert.Equal(1680, detail.TotalDurationSeconds);
        Assert.Equal("Felt steady", detail.Notes);
        Assert.Equal(2, viewModel.ExerciseGroups.SelectMany(group => group.EditableSets).Count());

        var set = Assert.Single(viewModel.ExerciseGroups.SelectMany(group => group.EditableSets)
            .Where(item => item.SetNumber == 2));
        set.WeightInput = "25";
        set.RepsInput = "10";
        await viewModel.SaveSetEditAsync(set);
        var update = Assert.Single(archive.SetUpdates);
        Assert.Equal(sessionId, set.WorkoutSessionLogId);
        Assert.Equal((set.Id, 25d, 10), update);
        Assert.False(set.IsEditing);

        await viewModel.SaveSessionNotesAsync();
        var notes = Assert.Single(archive.NoteUpdates);
        Assert.Equal(sessionId, notes.Id);
        Assert.Equal("Felt steady", notes.Notes);
    }

    private static readonly Guid HistoryAccount = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static CachedScreen<WorkoutHistoryFirstPage> HistoryScreen(CacheRig rig) =>
        new(rig.Cache, rig.Clock, "workout-history-first", 1,
            comparer: JsonValueEqualityComparer<WorkoutHistoryFirstPage>.Instance);

    [Fact]
    public async Task Cached_history_first_page_paints_before_the_live_answer_and_shows_no_cover()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(HistoryAccount);
        var sessionId = Guid.NewGuid();
        // An earlier session saved the first page.
        var earlier = new WorkoutHistoryViewModel(new ArchiveFake(sessionId), firstPageScreen: HistoryScreen(rig),
            accountIdProvider: _ => Task.FromResult<Guid?>(HistoryAccount));
        await earlier.InitializeAsync();
        Assert.Single(earlier.Sessions);

        // A restart, with the live answer still on the way.
        var archive = new ArchiveFake(sessionId)
        {
            FirstMonths = new TaskCompletionSource<IReadOnlyList<HistoryMonthOptionDto>>(
                TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var vm = new WorkoutHistoryViewModel(archive, firstPageScreen: HistoryScreen(rig),
            accountIdProvider: _ => Task.FromResult<Guid?>(HistoryAccount));
        var load = vm.InitializeAsync();
        for (var attempt = 0; attempt < 400 && vm.Sessions.Count == 0; attempt++)
            await Task.Delay(5);

        Assert.Single(vm.Sessions);
        Assert.True(vm.HasLoadedHistory);
        Assert.False(vm.IsPageLoading);
        // The copy paints and returns; the live refresh runs quietly in the background.
        Assert.Equal(1, archive.MonthCalls);

        archive.FirstMonths.SetResult([]);
        await load;
        await Task.Delay(50);
        Assert.Single(vm.Sessions);
        Assert.False(vm.IsPageLoading);
    }

    [Fact]
    public async Task A_finished_workout_opens_over_the_known_history_with_its_name_before_any_answer()
    {
        using var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(HistoryAccount);
        var sessionId = Guid.NewGuid();
        var earlier = new WorkoutHistoryViewModel(new ArchiveFake(sessionId), firstPageScreen: HistoryScreen(rig),
            accountIdProvider: _ => Task.FromResult<Guid?>(HistoryAccount));
        await earlier.InitializeAsync();
        var archive = new ArchiveFake(sessionId)
        {
            FirstMonths = new(TaskCreationOptions.RunContinuationsAsynchronously),
            PendingDetail = new(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var vm = new WorkoutHistoryViewModel(archive, firstPageScreen: HistoryScreen(rig),
            accountIdProvider: _ => Task.FromResult<Guid?>(HistoryAccount));

        var load = vm.InitializeAsync(sessionId);
        for (var attempt = 0; attempt < 400 && !vm.IsDetailSheetVisible; attempt++) await Task.Delay(5);

        Assert.Single(vm.Sessions);
        Assert.True(vm.IsDetailSheetVisible);
        Assert.Equal("Synthetic", vm.DetailTitle);
        Assert.Equal([Time(UiTextCatalog.Get("Workout_History_DurationUnderMinute"))], vm.DetailMetrics);

        archive.PendingDetail.SetResult(new WorkoutArchiveDetailDto(sessionId, "Synthetic", DateTime.UtcNow,
            DateTime.UtcNow, 30, 0, null, null, []));
        await load;
        Assert.True(vm.IsDetailLoaded);
    }

    private sealed class ArchiveFake(Guid sessionId) : IWorkoutArchiveUseCase
    {
        public bool FailNextMonths { get; set; }
        public WorkoutArchiveDetailDto? DetailOverride { get; set; }
        public List<(Guid Id, double WeightKg, int RepsCompleted)> SetUpdates { get; } = [];
        public List<(Guid Id, string Notes, int? Rpe)> NoteUpdates { get; } = [];
        public bool FailNextDetail { get; set; }
        public bool FailNextSetUpdate { get; set; }
        public int MonthCalls { get; private set; }
        public int DetailCalls { get; private set; }
        public TaskCompletionSource<WorkoutArchiveDetailDto>? PendingDetail { get; set; }
        public TaskCompletionSource<IReadOnlyList<HistoryMonthOptionDto>>? FirstMonths { get; set; }

        public Task<IReadOnlyList<HistoryMonthOptionDto>> GetAvailableHistoryMonthsAsync(CancellationToken ct = default)
        {
            MonthCalls++;
            if (FailNextMonths)
            {
                FailNextMonths = false;
                throw new InvalidOperationException("Synthetic failure");
            }
            return MonthCalls == 1 && FirstMonths is not null
                ? FirstMonths.Task
                : Task.FromResult<IReadOnlyList<HistoryMonthOptionDto>>([]);
        }

        public Task<IReadOnlyList<WorkoutArchiveSummaryDto>> GetWorkoutHistoryAsync(int limit, int offset, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<WorkoutArchiveSummaryDto>>([new(sessionId, "Synthetic", DateTime.UtcNow,
                DateTime.UtcNow, 30, 0, null, null, 0, [])]);
        public Task<IReadOnlyList<WorkoutArchiveSummaryDto>> GetWorkoutHistoryByMonthAsync(int year, int month, int limit = 100, int offset = 0, CancellationToken ct = default) =>
            GetWorkoutHistoryAsync(limit, offset, ct);
        public Task<int> GetTotalSessionsCountAsync(CancellationToken ct = default) => Task.FromResult(1);
        public Task<int> GetWorkoutHistoryCountByMonthAsync(int year, int month, CancellationToken ct = default) => Task.FromResult(1);
        public Task<WorkoutArchiveDetailDto> GetWorkoutSessionDetailAsync(Guid id, CancellationToken ct = default)
        {
            DetailCalls++;
            if (FailNextDetail)
            {
                FailNextDetail = false;
                throw new InvalidOperationException("Synthetic failure");
            }
            return PendingDetail?.Task ?? Task.FromResult(DetailOverride is { } detail
                ? detail with { Id = id }
                : new WorkoutArchiveDetailDto(id, "Synthetic", DateTime.UtcNow,
                    DateTime.UtcNow, 30, 0, null, null, []));
        }
        public Task UpdateWorkoutSessionNotesAsync(Guid id, string notes, int? rpe, CancellationToken ct = default)
        {
            NoteUpdates.Add((id, notes, rpe));
            return Task.CompletedTask;
        }
        public Task UpdateExerciseSetAsync(Guid id, double weightKg, int repsCompleted, CancellationToken ct = default)
        {
            if (FailNextSetUpdate)
            {
                FailNextSetUpdate = false;
                throw new InvalidOperationException("Synthetic failure");
            }
            SetUpdates.Add((id, weightKg, repsCompleted));
            return Task.CompletedTask;
        }
    }
}
