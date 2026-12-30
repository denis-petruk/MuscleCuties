using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UI.Services.Api;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Workout.Archive;

namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>
///     Archive state: completed sessions grouped by week, with their detail.
/// </summary>
public partial class WorkoutHistoryViewModel : ObservableObject
{
    public const string CompletedSessionContextKey = "completedWorkoutSessionId";
    private const int PageSize = 25;
    private const double KilogramRoundingThreshold = 1000.0;
    private const int StatusMessageVisibilityMilliseconds = 3000;
    private readonly Func<Task>? _navigateBackAsync;
    private readonly Func<Task>? _openTrainAsync;
    private readonly IWorkoutArchiveUseCase _workoutArchiveUseCase;
    private readonly CachedScreen<WorkoutHistoryFirstPage>? _firstPageScreen;
    private readonly Func<CancellationToken, Task<Guid?>>? _accountIdProvider;

    [ObservableProperty] private string _currentFilterTitle = UiTextCatalog.Get("Workout_History_AllMonths");

    private int _currentOffset;

    /// <summary>The known numbers of the open session, one tile each; the list's numbers until its record arrives.</summary>
    [ObservableProperty] private IReadOnlyList<WorkoutMetric> _detailMetrics = [];

    /// <summary>Said once under the date when a session kept totals only; empty otherwise.</summary>
    [ObservableProperty] private string _detailNote = string.Empty;

    [ObservableProperty] private string _detailStartedFormatted = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetailChanges), nameof(HasSheetFooter))]
    private string _editingNotes = string.Empty;

    [ObservableProperty] private int? _editingRpe;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetailChanges), nameof(HasSheetFooter))]
    private string _editingRpeText = string.Empty;

    [ObservableProperty] private string _rpeValidationError = string.Empty;

    [ObservableProperty] private string _errorMessage = string.Empty;

    private int _listRequestId;
    private int _detailRequestId;
    private int _statusVersion;
    private MonthFilterItem? _requestedMonth;
    private bool _failedLoadWasNextPage;
    private Guid? _pendingSessionId;

    [ObservableProperty]
    private bool _hasMoreSessions;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPageLoading), nameof(IsRefreshingHistory), nameof(HasNoSessions))]
    [NotifyPropertyChangedFor(nameof(IsHistoryPending), nameof(ShowHistoryHeader))]
    private bool _hasLoadedHistory;

    /// <summary>True when there are at least two real months, so the month filter is worth showing.</summary>
    [ObservableProperty]
    private bool _hasMonthChoices;

    // Session Detail Sheet state
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSheetStatusVisible), nameof(IsPageStatusVisible))]
    private bool _isDetailSheetVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowInitialLoadError), nameof(ShowFooterLoadError), nameof(HasNoSessions), nameof(ShowHistoryHeader))]
    private bool _isError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPageLoading), nameof(IsRefreshingHistory), nameof(HasNoSessions))]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPageLoading))]
    private bool _isLoadingDetail;

    [ObservableProperty] private bool _isLoadingMore;

    [ObservableProperty] private bool _isSavingNotes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSheetStatusVisible), nameof(IsPageStatusVisible), nameof(HasSheetFooter))]
    private bool _isStatusVisible;

    [ObservableProperty]
    private string _lifetimeVolumeFormatted =
        UiTextCatalog.Format("Workout_History_ValueKgFormat", "0");

    [ObservableProperty] private double _lifetimeVolumeKg;

    [ObservableProperty] private MonthFilterItem? _selectedMonth;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDetailLoaded), nameof(HasDetailChanges), nameof(HasSheetFooter))]
    private WorkoutArchiveDetailDto? _selectedSessionDetail;

    [ObservableProperty] private string _statusMessage = string.Empty;

    [ObservableProperty] private int _totalSessionsCount;

    /// <summary>Takes the archive use case and the back navigation callback.</summary>
    public WorkoutHistoryViewModel(
        IWorkoutArchiveUseCase workoutArchiveUseCase,
        Func<Task>? navigateBackAsync = null,
        Func<Task>? openTrainAsync = null,
        CachedScreen<WorkoutHistoryFirstPage>? firstPageScreen = null,
        Func<CancellationToken, Task<Guid?>>? accountIdProvider = null)
    {
        _workoutArchiveUseCase = workoutArchiveUseCase;
        _navigateBackAsync = navigateBackAsync;
        _openTrainAsync = openTrainAsync;
        _firstPageScreen = firstPageScreen;
        _accountIdProvider = accountIdProvider;
    }

    /// <summary>Archived sessions shown in the history list.</summary>
    public ObservableCollection<WorkoutArchiveSummaryDto> Sessions { get; } = [];

    /// <summary>The months the history can be filtered to.</summary>
    public ObservableCollection<MonthFilterItem> AvailableMonths { get; } = [];

    /// <summary>The exercise groups of the open session.</summary>
    public ObservableCollection<ExerciseSetsUiGroup> ExerciseGroups { get; } = [];

    /// <summary>Keeps the tiles equal to the record, also after a correction was stored.</summary>
    partial void OnSelectedSessionDetailChanged(WorkoutArchiveDetailDto? value)
    {
        if (value is not null)
            ShowMetrics(value.TotalDurationSeconds, value.TotalVolumeKg, value.DistanceKm, value.RpeRating);
    }

    private void ShowMetrics(int seconds, double volumeKg, decimal? distanceKm, int? effort) =>
        DetailMetrics = new[]
        {
            WorkoutMetric.Duration(seconds),
            volumeKg > 0 ? new WorkoutMetric(FormatKilograms(volumeKg), UiTextCatalog.Get("Workout_History_VolumeHeader")) : null,
            distanceKm is > 0 and var distance
                ? new WorkoutMetric(UiTextCatalog.Format("Workout_History_DistanceFormat", distance),
                    UiTextCatalog.Get("Workout_History_DistanceHeader")) : null,
            WorkoutMetric.Effort(effort)
        }.OfType<WorkoutMetric>().ToList();

    /// <summary>Loads the history the page opens with.</summary>
    public async Task InitializeAsync(Guid? completedSessionId = null)
    {
        _pendingSessionId = completedSessionId;
        await LoadHistoryAsync();
    }

    /// <summary>Clears archived data and invalidates loads when the user leaves the page.</summary>
    internal void Deactivate()
    {
        _listRequestId++;
        CloseSessionDetail();
        _statusVersion++;
        IsStatusVisible = false;
        IsLoading = false;
        IsLoadingMore = false;
        HasLoadedHistory = false;
        HasMoreSessions = false;
        ClearLoadError();
        _requestedMonth = null;
        _pendingSessionId = null;
        SelectedMonth = null;
        CurrentFilterTitle = UiTextCatalog.Get("Workout_History_AllMonths");
        AvailableMonths.Clear();
        HasMonthChoices = false;
        TotalSessionsCount = 0;
        _currentOffset = 0;
        ApplySessions([]);
    }

    /// <summary>Loads the history.</summary>
    [RelayCommand]
    public async Task LoadHistoryAsync()
    {
        if (await TryShowCachedFirstPageAsync() is { } scope)
        {
            // The copy is on screen: refresh it quietly, with no cover and no list spinner.
            _ = _firstPageScreen!.RefreshAsync(scope, FetchFirstPageAsync, page =>
            {
                if (IsAllMonthsRequested) ApplyFirstPage(page);
            });
            await OpenPendingSessionAsync();
            return;
        }

        if (await LoadFirstPageAsync(_requestedMonth, refreshMonths: true)) await OpenPendingSessionAsync();
    }

    /// <summary>Opens the finished workout this page was opened for; it stays pending until its record has arrived.</summary>
    private async Task OpenPendingSessionAsync()
    {
        if (_pendingSessionId is { } sessionId && await OpenSessionDetailAsync(sessionId) && _pendingSessionId == sessionId)
            _pendingSessionId = null;
    }

    /// <summary>Filters the history to a month.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    public Task SelectMonthAsync(MonthFilterItem? month)
    {
        if (month is null || (SameMonth(month, _requestedMonth) && !IsError))
            return Task.CompletedTask;

        return LoadFirstPageAsync(month, refreshMonths: false);
    }

    /// <summary>Shows the history unfiltered.</summary>
    [RelayCommand]
    public async Task ShowAllMonthsAsync()
    {
        var all = AvailableMonths.FirstOrDefault(m => m.IsAllMonths);
        if (all is not null)
            await SelectMonthAsync(all);
    }

    private bool IsAllMonthsRequested => _requestedMonth is null || _requestedMonth.IsAllMonths;

    /// <summary>
    /// Paints the unfiltered first page from the encrypted copy when this is the first load.
    /// Returns the scope when content was shown, otherwise null, and the live path runs as before.
    /// </summary>
    private async Task<ScreenScope?> TryShowCachedFirstPageAsync()
    {
        if (_firstPageScreen is null || _accountIdProvider is null ||
            HasLoadedHistory || !IsAllMonthsRequested)
            return null;

        var accountId = await _accountIdProvider(CancellationToken.None);
        if (accountId is null) return null;

        var scope = new ScreenScope(accountId.Value);
        var shown = await _firstPageScreen.HydrateAsync(scope);
        if (shown is null) return null;

        ApplyFirstPage(shown);
        return scope;
    }

    /// <summary>The unfiltered first page as the server answers it: months, the first page of sessions and the total.</summary>
    private async Task<WorkoutHistoryFirstPage> FetchFirstPageAsync(CancellationToken cancellationToken)
    {
        var months = await _workoutArchiveUseCase.GetAvailableHistoryMonthsAsync(cancellationToken);
        var sessions = await _workoutArchiveUseCase.GetWorkoutHistoryAsync(PageSize, 0, cancellationToken);
        var total = await _workoutArchiveUseCase.GetTotalSessionsCountAsync(cancellationToken);
        return new WorkoutHistoryFirstPage(sessions, total, months);
    }

    /// <summary>Shows the unfiltered first page: the month choices, the sessions and the pagination.</summary>
    private void ApplyFirstPage(WorkoutHistoryFirstPage page)
    {
        var all = new MonthFilterItem(0, 0, UiTextCatalog.Get("Workout_History_AllMonths"), true);
        AvailableMonths.Clear();
        AvailableMonths.Add(all);
        foreach (var option in page.Months)
            AvailableMonths.Add(new MonthFilterItem(option.Year, option.Month,
                DisplayFormat.MonthYear(new DateTime(option.Year, option.Month, 1))));
        HasMonthChoices = AvailableMonths.Count > 2;
        foreach (var option in AvailableMonths)
            option.IsSelected = SameMonth(option, all);
        SelectedMonth = all;
        _requestedMonth = all;
        CurrentFilterTitle = all.DisplayName;
        TotalSessionsCount = page.TotalSessions;
        ApplySessions(page.Sessions);
        _currentOffset = page.Sessions.Count;
        UpdatePagination(page.Sessions.Count);
        HasLoadedHistory = true;
    }

    /// <summary>Stores the unfiltered first page the server just answered, so the next open paints it.</summary>
    private async Task SaveFirstPageAsync(WorkoutHistoryFirstPage page)
    {
        if (_firstPageScreen is null || _accountIdProvider is null) return;
        var accountId = await _accountIdProvider(CancellationToken.None);
        if (accountId is null) return;

        var scope = new ScreenScope(accountId.Value);
        await _firstPageScreen.HydrateAsync(scope); // sets the scope the local write is keyed by
        await _firstPageScreen.ApplyLocalWriteAsync(scope, _ => page);
    }

    private async Task<bool> LoadFirstPageAsync(MonthFilterItem? month, bool refreshMonths)
    {
        var requestId = ++_listRequestId;
        _requestedMonth = month;
        IsLoading = true;
        IsLoadingMore = false;
        ClearLoadError();

        try
        {
            List<MonthFilterItem>? months = null;
            IReadOnlyList<HistoryMonthOptionDto>? distinctMonths = null;
            if (refreshMonths)
            {
                distinctMonths = await _workoutArchiveUseCase.GetAvailableHistoryMonthsAsync();
                if (requestId != _listRequestId) return false;

                months = [new MonthFilterItem(0, 0, UiTextCatalog.Get("Workout_History_AllMonths"), true)];
                months.AddRange(distinctMonths.Select(option => new MonthFilterItem(option.Year, option.Month,
                    DisplayFormat.MonthYear(new DateTime(option.Year, option.Month, 1)))));
                month = months.Find(option => SameMonth(option, month)) ?? months[0];
            }

            var sessions = await FetchSessionsAsync(month, 0);
            if (requestId != _listRequestId) return false;

            var total = month is { IsAllMonths: false }
                ? await _workoutArchiveUseCase.GetWorkoutHistoryCountByMonthAsync(month.Year, month.Month)
                : await _workoutArchiveUseCase.GetTotalSessionsCountAsync();
            if (requestId != _listRequestId) return false;

            if (months is not null)
            {
                AvailableMonths.Clear();
                foreach (var option in months)
                    AvailableMonths.Add(option);
            }
            HasMonthChoices = AvailableMonths.Count > 2;
            foreach (var option in AvailableMonths)
                option.IsSelected = SameMonth(option, month);
            SelectedMonth = month;
            _requestedMonth = month;
            CurrentFilterTitle = month?.DisplayName ?? UiTextCatalog.Get("Workout_History_AllMonths");

            TotalSessionsCount = total;
            ApplySessions(sessions);
            _currentOffset = sessions.Count;
            UpdatePagination(sessions.Count);
            HasLoadedHistory = true;
            if (distinctMonths is not null && month is { IsAllMonths: true })
                await SaveFirstPageAsync(new WorkoutHistoryFirstPage(sessions, total, distinctMonths));
            return true;
        }
        catch (Exception ex)
        {
            if (requestId == _listRequestId)
                ShowLoadFailure(ex, refreshMonths ? "Workout_History_Error_Load" : "Workout_History_Error_Filter");
            return false;
        }
        finally
        {
            if (requestId == _listRequestId) IsLoading = false;
        }
    }

    /// <summary>Loads the next page of history.</summary>
    [RelayCommand]
    public Task LoadNextPageAsync() => IsError ? Task.CompletedTask : LoadNextPageCoreAsync();

    private async Task LoadNextPageCoreAsync()
    {
        if (IsLoading || IsLoadingMore || !HasMoreSessions)
            return;

        var requestId = _listRequestId;
        IsLoadingMore = true;
        ClearLoadError();
        try
        {
            var nextSessions = await FetchSessionsAsync(SelectedMonth, _currentOffset);
            if (requestId != _listRequestId) return;

            ApplySessions(nextSessions, true);
            _currentOffset += nextSessions.Count;
            UpdatePagination(nextSessions.Count);
        }
        catch (Exception ex)
        {
            if (requestId == _listRequestId)
                ShowLoadFailure(ex, "Workout_History_Error_LoadMore", wasNextPage: true);
        }
        finally
        {
            if (requestId == _listRequestId) IsLoadingMore = false;
        }
    }

    private Task<IReadOnlyList<WorkoutArchiveSummaryDto>> FetchSessionsAsync(MonthFilterItem? month, int offset) =>
        month is { IsAllMonths: false }
            ? _workoutArchiveUseCase.GetWorkoutHistoryByMonthAsync(month.Year, month.Month, PageSize, offset)
            : _workoutArchiveUseCase.GetWorkoutHistoryAsync(PageSize, offset);

    private static bool SameMonth(MonthFilterItem? first, MonthFilterItem? second) =>
        first?.Year == second?.Year && first?.Month == second?.Month;

    private void UpdatePagination(int receivedCount) =>
        HasMoreSessions = receivedCount >= PageSize && (TotalSessionsCount == 0 || _currentOffset < TotalSessionsCount);

    /// <summary>Puts the loaded sessions into the list, either replacing it or appending for the next page, and keeps the</summary>
    /// lifetime volume from being counted twice on append.</summary>
    private void ApplySessions(IReadOnlyList<WorkoutArchiveSummaryDto> history, bool isAppend = false)
    {
        var currentTotal = isAppend ? LifetimeVolumeKg : 0.0;
        if (!isAppend) Sessions.Clear();

        foreach (var session in history)
            if (!Sessions.Any(s => s.Id == session.Id))
            {
                Sessions.Add(session);
                currentTotal += session.TotalVolumeKg;
            }

        LifetimeVolumeKg = Math.Round(currentTotal, 0);
        LifetimeVolumeFormatted = FormatKilograms(LifetimeVolumeKg);

        OnPropertyChanged(nameof(HasSessions));
        OnPropertyChanged(nameof(ShowHistoryHeader));
        OnPropertyChanged(nameof(HasNoSessions));
        OnPropertyChanged(nameof(IsFirstEntry));
        OnPropertyChanged(nameof(ShowHistorySummary));
        NotifyBloomHistory();
    }

    /// <summary>The name of the open session, known before its record arrives.</summary>
    [ObservableProperty] private string _detailTitle = string.Empty;
    /// <summary>The exercises the list already names, shown until the recorded sets arrive.</summary>
    [ObservableProperty] private IReadOnlyList<string> _detailKnownExercises = [];

    /// <summary>Fills the sheet with what the list knows, so it opens with content and its final height.</summary>
    private void ShowKnownDetail(WorkoutArchiveSummaryDto? summary)
    {
        DetailTitle = summary?.WorkoutName ?? UiTextCatalog.Get("Workout_History_CompletedSessionsTitle");
        DetailStartedFormatted = (summary?.AccountLocalStartedAt ?? summary?.StartedAt) is not { } startedAt ? string.Empty
            : summary?.AccountLocalStartedAt is null ? DisplayFormat.DateWithWeekday(startedAt)
            : DisplayFormat.DateWithWeekdayStamp(startedAt);
        ShowMetrics(summary?.TotalDurationSeconds ?? 0, summary?.TotalVolumeKg ?? 0, summary?.DistanceKm, summary?.RpeRating);
        DetailNote = string.Empty;
        DetailKnownExercises = summary?.PrimaryExercises.Select(UiTextCatalog.TranslateRuntimeText).ToList() ?? [];
    }

    /// <summary>Opens one session's detail.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    public async Task OpenSessionDetailAsync(WorkoutArchiveSummaryDto summary) =>
        await OpenSessionDetailAsync(summary.Id);

    private async Task<bool> OpenSessionDetailAsync(Guid sessionId)
    {
        var requestId = ++_detailRequestId;
        ShowKnownDetail(Sessions.FirstOrDefault(item => item.Id == sessionId));
        IsLoadingDetail = true;
        // The sheet goes up on the tap rather than after the response: opening it late left the tap unanswered
        // and then popped a filled sheet over the page. It keeps its full height while it loads.
        IsDetailSheetVisible = true;
        try
        {
            var detail = await _workoutArchiveUseCase.GetWorkoutSessionDetailAsync(sessionId);
            if (requestId != _detailRequestId)
                return false;
            EditingNotes = detail.Notes ?? string.Empty;
            EditingRpe = detail.RpeRating;
            EditingRpeText = detail.RpeRating?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            SelectedSessionDetail = detail;
            DetailTitle = detail.WorkoutName;

            var startedAt = detail.AccountLocalStartedAt ?? detail.StartedAt;
            // An old record without a time zone has no clock time worth trusting: its day is enough.
            DetailStartedFormatted = detail.TimePrecision == "legacyUnknown" ||
                                     (detail.AccountLocalStartedAt is null && startedAt.TimeOfDay == TimeSpan.Zero)
                ? DisplayFormat.DateWithWeekday(startedAt)
                : DisplayFormat.DateWithWeekdayStamp(startedAt);
            // A walk or a yoga session has no sets by nature, so only lost sets are worth a word.
            DetailNote = detail.DetailKind == "aggregateOnly"
                ? UiTextCatalog.Get("Workout_History_AggregateOnlyNote")
                : string.Empty;
            RpeValidationError = string.Empty;

            ExerciseGroups.Clear();
            var grouped = detail.Sets
                .GroupBy(s => s.ExerciseName, StringComparer.OrdinalIgnoreCase);

            foreach (var grp in grouped)
            {
                var groupUi = new ExerciseSetsUiGroup(UiTextCatalog.TranslateRuntimeText(grp.Key),
                    grp.Select(set => set.PublicExerciseId).FirstOrDefault(id => id is not null));
                var workingSets = 0;
                foreach (var set in grp.OrderBy(s => s.SetNumber))
                {
                    if (!set.IsWarmup) workingSets++;
                    groupUi.Sets.Add(set);
                    groupUi.EditableSets.Add(new EditableExerciseSetItem(
                        set.Id,
                        set.WorkoutSessionLogId,
                        set.ExerciseName,
                        set.SetNumber,
                        set.WeightKg,
                        set.RepsCompleted,
                        set.IsWarmup,
                        set.RestTimeSeconds) { WorkingSetNumber = workingSets });
                }

                groupUi.RefreshSummary();
                ExerciseGroups.Add(groupUi);
            }
            OnPropertyChanged(nameof(HasExerciseGroups));

            IsDetailSheetVisible = true;
            return true;
        }
        catch (Exception ex)
        {
            if (requestId == _detailRequestId)
            {
                IsDetailSheetVisible = false;
                if (_pendingSessionId == sessionId)
                    ShowLoadFailure(ex, "Workout_History_Error_Detail");
                else
                    ShowFailure(ex, "Workout_History_Error_Detail");
            }
            return false;
        }
        finally
        {
            if (requestId == _detailRequestId)
                IsLoadingDetail = false;
        }
    }

    /// <summary>Closes the session detail.</summary>
    [RelayCommand]
    public void CloseSessionDetail()
    {
        _detailRequestId++;
        IsLoadingDetail = false;
        IsDetailSheetVisible = false;
        SelectedSessionDetail = null;
        EditingNotes = string.Empty;
        EditingRpe = null;
        EditingRpeText = string.Empty;
        RpeValidationError = string.Empty;
        ExerciseGroups.Clear();
        OnPropertyChanged(nameof(HasExerciseGroups));
    }

    /// <summary>Saves an edited set.</summary>
    [RelayCommand]
    public async Task SaveSetEditAsync(EditableExerciseSetItem? item)
    {
        if (item is null || item.IsSaving || SelectedSessionDetail?.Id != item.WorkoutSessionLogId)
            return;

        var detailRequestId = _detailRequestId;
        var groups = ExerciseGroups.ToArray();
        var recorded = (item.WeightKg, item.RepsCompleted);
        item.SyncFromInputs();
        item.IsSaving = true;
        try
        {
            await _workoutArchiveUseCase.UpdateExerciseSetAsync(
                item.Id,
                item.WeightKg,
                item.RepsCompleted);

            if (detailRequestId != _detailRequestId)
                return;

            item.IsSaved = true;
            // Back to the recorded value: the row is a log entry again once its correction is stored.
            item.IsEditing = false;

            // Refresh group summary
            var group = groups.FirstOrDefault(g => g.EditableSets.Contains(item));
            group?.RefreshSummary();

            // Recalculate detail volume
            var totalVol = groups.SelectMany(g => g.EditableSets)
                .Where(s => !s.IsWarmup)
                .Sum(s => s.WeightKg * s.RepsCompleted);
            if (SelectedSessionDetail is { } current)
                SelectedSessionDetail = current with { TotalVolumeKg = totalVol };

            // Update in-memory session summary item in Sessions feed
            var match = Sessions.FirstOrDefault(s => s.Id == item.WorkoutSessionLogId);
            if (match is not null)
            {
                var diff = Math.Round(totalVol, 1) - match.TotalVolumeKg;
                var updatedVolume = Math.Max(0, Math.Round(LifetimeVolumeKg + diff, 0));
                LifetimeVolumeKg = updatedVolume;
                LifetimeVolumeFormatted = FormatKilograms(LifetimeVolumeKg);

                var updatedSummary = match with
                {
                    TotalVolumeKg = Math.Round(totalVol, 1)
                };
                var idx = Sessions.IndexOf(match);
                Sessions[idx] = updatedSummary;
                SyncRows();
            }

            if (detailRequestId == _detailRequestId)
                ShowStatus(UiTextCatalog.Format(
                    "Workout_History_SetUpdatedFormat",
                    item.SetLabel,
                    item.ValueText));
        }
        catch (Exception ex)
        {
            // The fields keep what she typed; the record keeps what is stored.
            (item.WeightKg, item.RepsCompleted) = recorded;
            if (detailRequestId == _detailRequestId)
                ShowFailure(ex, "Workout_History_Error_UpdateSet");
        }
        finally
        {
            item.IsSaving = false;
        }
    }

    /// <summary>True once the opened session's detail is in the sheet; until then the sheet shows its loader.</summary>
    public bool IsDetailLoaded => SelectedSessionDetail is not null;
    /// <summary>The status line inside an open sheet, where the page's own toast would sit behind the sheet.</summary>
    public bool IsSheetStatusVisible => IsStatusVisible && IsDetailSheetVisible;
    /// <summary>The page's status line, hidden while a sheet covers the bottom of the page.</summary>
    public bool IsPageStatusVisible => IsStatusVisible && !IsDetailSheetVisible;
    /// <summary>True when the open session recorded sets.</summary>
    public bool HasExerciseGroups => ExerciseGroups.Count > 0;
    /// <summary>True while the notes or the effort in the sheet differ from the stored record, so there is something to save.</summary>
    public bool HasDetailChanges => SelectedSessionDetail is { } detail &&
        (EditingNotes.Trim() != (detail.Notes ?? string.Empty).Trim() ||
         EditingRpeText.Trim() != (detail.RpeRating?.ToString(CultureInfo.InvariantCulture) ?? string.Empty));
    /// <summary>The strip under the record appears only with something to save or to say.</summary>
    public bool HasSheetFooter => IsDetailLoaded && (HasDetailChanges || IsStatusVisible);

    /// <summary>True when the history has sessions.</summary>
    public bool HasSessions => Sessions.Count > 0;
    /// <summary>True when a successful request returned an empty history.</summary>
    public bool HasNoSessions => HasLoadedHistory && !IsLoading && !IsError && !HasSessions;
    /// <summary>Only celebrate a single unfiltered record, never a page or month of a larger archive.</summary>
    public bool IsFirstEntry => !IsFilteredByMonth && TotalSessionsCount == 1 && Sessions.Count == 1;
    /// <summary>Established archives show aggregate context above their records.</summary>
    public bool ShowHistorySummary => HasSessions && !IsFirstEntry;
    /// <summary>Shows the initial loading indicator while the first history loads. A session's detail loads inside its
    /// own sheet, so it must not raise the page spinner over it: the sheet (already on screen) carries that state.</summary>
    public bool IsPageLoading => AppPageLoadGate.IsLoading(IsLoading, HasLoadedHistory);
    /// <summary>True until the first page of sessions is known; the hero and an empty track stand in for it.</summary>
    public bool IsHistoryPending => !HasLoadedHistory;
    /// <summary>True when the hero above the sessions shows.</summary>
    public bool ShowHistoryHeader => HasSessions || (IsHistoryPending && !ShowInitialLoadError);
    /// <summary>Shows the header indicator while existing history stays on screen.</summary>
    public bool IsRefreshingHistory => IsLoading && HasLoadedHistory;
    /// <summary>True when a month filter is applied.</summary>
    public bool IsFilteredByMonth => SelectedMonth is not null && !SelectedMonth.IsAllMonths;
    /// <summary>True when the first load failed.</summary>
    public bool ShowInitialLoadError => IsError && (Sessions.Count == 0 || _pendingSessionId is not null);
    /// <summary>True when a page load failed.</summary>
    public bool ShowFooterLoadError => IsError && Sessions.Count > 0 && _pendingSessionId is null;

    /// <summary>Refreshes the filter flag when the month changes.</summary>
    partial void OnSelectedMonthChanged(MonthFilterItem? value)
    {
        OnPropertyChanged(nameof(IsFilteredByMonth));
    }

    /// <summary>Refreshes the edit state when the effort text changes.</summary>
    partial void OnEditingRpeTextChanged(string value)
    {
        RpeValidationError = string.Empty;
        var trimmed = value?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
        {
            EditingRpe = null;
            return;
        }

        if (int.TryParse(trimmed, out var parsed) && parsed is >= 1 and <= 10)
            EditingRpe = parsed;
    }

    /// <summary>Retries the failed load.</summary>
    [RelayCommand]
    public Task RetryAsync()
    {
        return _failedLoadWasNextPage ? LoadNextPageCoreAsync() : LoadHistoryAsync();
    }

    /// <summary>Saves the session notes.</summary>
    [RelayCommand]
    public async Task SaveSessionNotesAsync()
    {
        if (SelectedSessionDetail is not { } detail || IsSavingNotes)
            return;

        var trimmedRpe = EditingRpeText?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(trimmedRpe))
        {
            if (!int.TryParse(trimmedRpe, out var parsedRpe) || parsedRpe is < 1 or > 10)
            {
                RpeValidationError = "Workout_History_RpeRangeError";
                return;
            }
            EditingRpe = parsedRpe;
        }
        else
        {
            EditingRpe = null;
        }

        RpeValidationError = string.Empty;
        var detailRequestId = _detailRequestId;
        var notes = EditingNotes.Trim();
        var rpe = EditingRpe;
        IsSavingNotes = true;
        try
        {
            await _workoutArchiveUseCase.UpdateWorkoutSessionNotesAsync(detail.Id, notes, rpe);

            if (detailRequestId != _detailRequestId)
                return;

            // Update in-memory session summary item in Sessions feed
            var match = Sessions.FirstOrDefault(s => s.Id == detail.Id);
            if (match is not null)
            {
                var updatedSummary = match with
                {
                    Notes = notes,
                    RpeRating = rpe
                };
                var idx = Sessions.IndexOf(match);
                Sessions[idx] = updatedSummary;
                SyncRows();
            }

            SelectedSessionDetail = SelectedSessionDetail! with { Notes = notes, RpeRating = rpe };
            ShowStatus(UiTextCatalog.Get("Workout_History_NotesUpdatedMessage"));
        }
        catch (Exception ex)
        {
            if (detailRequestId == _detailRequestId)
                ShowFailure(ex, "Workout_History_Error_Save");
        }
        finally
        {
            IsSavingNotes = false;
        }
    }

    /// <summary>Opens the training tab without starting an activity.</summary>
    [RelayCommand]
    private Task OpenTrainAsync() => _openTrainAsync?.Invoke() ?? Task.CompletedTask;

    /// <summary>Returns to the previous page.</summary>
    [RelayCommand]
    public async Task NavigateBackAsync()
    {
        if (_navigateBackAsync is not null)
            await _navigateBackAsync();
    }

    private void ClearLoadError()
    {
        _failedLoadWasNextPage = false;
        IsError = false;
        ErrorMessage = string.Empty;
    }

    private void ShowLoadFailure(Exception exception, string fallbackKey, bool wasNextPage = false)
    {
        Trace.WriteLine($"[WorkoutHistoryViewModel] {fallbackKey} ({exception.GetType().Name}).");
        _failedLoadWasNextPage = wasNextPage;
        ErrorMessage = ApiFailurePresenter.FromException(exception, fallbackKey).MessageText;
        IsError = true;
    }

    /// <summary>Reports an action failure as a transient notice.</summary>
    private void ShowFailure(Exception exception, string fallbackKey)
    {
        Trace.WriteLine($"[WorkoutHistoryViewModel] {fallbackKey} ({exception.GetType().Name}).");
        ShowStatus(ApiFailurePresenter.FromException(exception, fallbackKey).MessageText);
    }

    /// <summary>A weight in kilograms as text.</summary>
    private static string FormatKilograms(double kilograms) =>
        UiTextCatalog.Format(
            "Workout_History_ValueKgFormat",
            kilograms > KilogramRoundingThreshold
                ? DisplayFormat.Number(kilograms)
                : DisplayFormat.WholeNumber(kilograms));

    /// <summary>Shows a transient status line; a newer message supersedes the older one's timer.</summary>
    private void ShowStatus(string message)
    {
        StatusMessage = message;
        IsStatusVisible = true;
        var version = ++_statusVersion;
        _ = HideStatusAsync(version);
    }

    /// <summary>Hides the status line after its delay, unless a newer message has replaced it meanwhile.</summary>
    private async Task HideStatusAsync(int version)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(StatusMessageVisibilityMilliseconds));
            if (version != _statusVersion)
                return;

            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (version == _statusVersion)
                    IsStatusVisible = false;
            });
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WorkoutHistoryViewModel] Hide status failed ({ex.GetType().Name}).");
        }
    }
}
