using System.Collections.ObjectModel;
using System.Diagnostics;
using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UI.Services.Dashboard;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>
/// The explicit plan changes on the ready week: a one-date move (B36) and a compared, confirmed future
/// replacement (B25). Both stay separate from the recurring preference, and neither changes the plan on screen
/// until the server answers with success.
/// </summary>
public partial class WorkoutViewModel
{
    private RollingPlanChangeFlow? _planChangeFlow;
    private Guid? _movingOccurrenceId;
    private DateOnly? _movingFromDate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlanChangeMessage))]
    private string _planChangeMessage = string.Empty;

    [ObservableProperty] private bool _isReplacementReviewVisible;
    [ObservableProperty] private bool _isReplacementBusy;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReplacementCurrent), nameof(CanRetryReplacement))]
    private string _replacementCurrentText = string.Empty;
    [ObservableProperty] private string _replacementRemovedText = string.Empty;
    [ObservableProperty] private string _replacementAddedText = string.Empty;
    /// <summary>True when the other plan keeps every exercise and only sets and time differ.</summary>
    [ObservableProperty] private bool _isReplacementDoseOnly;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReplacementProposal), nameof(ReplacementTitle))]
    private string _replacementProposedText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReplacementMessage), nameof(CanRetryReplacement))]
    private string _replacementMessage = string.Empty;

    /// <summary>True once the current plan is described.</summary>
    public bool HasReplacementCurrent => !string.IsNullOrEmpty(ReplacementCurrentText);

    /// <summary>Hidden only when the answer leaves nothing to confirm.</summary>
    public bool ShowsConfirmReplacement => IsReplacementBusy || HasReplacementComparison;

    /// <summary>True when a different plan is shown next to the current one.</summary>
    public bool HasReplacementProposal => !string.IsNullOrEmpty(ReplacementProposedText);

    /// <summary>A question while there is nothing to compare; the comparison names itself only when both plans are shown.</summary>
    public string ReplacementTitle => UiTextCatalog.Get(HasReplacementProposal ? "Workout_Replace_Title" : "Workout_Replace_Question");

    /// <summary>The shared change flow, created only when the rolling plan is wired.</summary>
    internal RollingPlanChangeFlow? PlanChanges => _planChangeFlow ??=
        _rollingGateway is not null && _rollingAccountIdProvider is not null
            ? new RollingPlanChangeFlow(_rollingGateway, _rollingAccountIdProvider)
            : null;

    /// <summary>Runs after a confirmed move, replacement or preference so Today reconciles too.</summary>
    public Action? PlanAdjusted { get; set; }

    /// <summary>True when a plan-change result is shown on the page.</summary>
    public bool HasPlanChangeMessage => !string.IsNullOrWhiteSpace(PlanChangeMessage);

    /// <summary>Takes the note about a saved change away: it was read, and the plan has moved on.</summary>
    internal void ClearPlanChangeNote() => PlanChangeMessage = string.Empty;

    /// <summary>True when the replacement sheet shows a status.</summary>
    public bool HasReplacementMessage => !string.IsNullOrWhiteSpace(ReplacementMessage);

    /// <summary>True when the confirmation is open and nothing is in flight.</summary>
    public bool CanConfirmReplacement => PlanChanges?.PendingReplacement is not null && !IsReplacementBusy;

    /// <summary>True once the requested plan can be compared with the current one.</summary>
    public bool HasReplacementComparison => PlanChanges?.PendingReplacement is not null;

    /// <summary>True when the comparison did not arrive and can be asked for again.</summary>
    public bool CanRetryReplacement => HasReplacementMessage && !HasReplacementComparison &&
        !HasReplacementCurrent && !IsReplacementBusy;

    /// <summary>True while a session is live, so replacement and moves stay closed.</summary>
    private bool HasActivePlanWork => HasInProgressWorkout || ReadyWorkout.CanResume ||
        ReadyWorkout.ActiveSessionId is not null;

    /// <summary>Today's ready occurrence, or the next planned one when today has none left.</summary>
    private Guid? MovableOccurrenceId => ReadyWorkout.OccurrenceId ?? NextSession?.OccurrenceId;

    /// <summary>Offers the one-date move for today's unstarted ready workout, or the next one on a rest day.</summary>
    public bool CanMoveReadyWorkout => PlanChanges is not null && MovableOccurrenceId is { } occurrenceId &&
        ReadyWorkout.Kind is not (ReadyWorkoutKind.Preparing or ReadyWorkoutKind.SafetyBlocked) &&
        RollingPlanChangeFlow.MoveBlockedReason(CurrentPlanBasis(), occurrenceId) is null;

    /// <summary>Offers the deliberate replacement only when a rolling plan exists.</summary>
    public bool CanRequestReplacement => PlanChanges is not null && ReadyWorkout.PlanId is not null &&
        ReadyWorkout.Kind is not (ReadyWorkoutKind.Preparing or ReadyWorkoutKind.SafetyBlocked);

    /// <summary>The plan as the user sees it right now.</summary>
    internal RollingPlanBasis CurrentPlanBasis() => new(
        DateOnly.FromDateTime(DateTime.Today), TimeZoneInfo.Local.Id,
        _rollingPlanVersion ?? ReadyWorkout.PlanVersion,
        _rollingEvidenceFingerprint ?? _readyWorkoutTracker?.EvidenceFingerprint,
        ReadyWorkout.Occurrences, HasActivePlanWork);

    /// <summary>Saves the recurring preference through the shared flow and refreshes both tabs on success.</summary>
    public async Task<RollingPlanChangeResult?> SaveFuturePreferenceChangeAsync(
        RollingFuturePreferenceDto preference, CancellationToken cancellationToken = default)
    {
        if (PlanChanges is null) return null;
        var result = await PlanChanges.SaveFuturePreferenceAsync(preference, CurrentPlanBasis(), cancellationToken)
            .ConfigureAwait(true);
        // Saving the preferences just before this moved the evidence, so the basis on screen is stale by our own
        // write. Resend once under the returned basis; the server reports a changed plan under another code.
        if (result.Response is { DiagnosticCode: RollingPlanDiagnosticCode.StaleEvidenceVersion } moved)
        {
            TakeRefreshedBasis(moved);
            result = await PlanChanges.SaveFuturePreferenceAsync(preference, CurrentPlanBasis(), cancellationToken)
                .ConfigureAwait(true);
        }

        if (result.Status == RollingPlanChangeStatus.Saved && result.Response is not null)
        {
            ApplyRollingResolution(result.Response);
            Invalidate();
            PlanAdjusted?.Invoke();
        }
        else if (result.Response is { Setup: not null } setup)
        {
            // Still no plan, but Today and Train must describe the choices just saved.
            ApplyRollingResolution(setup);
            PlanAdjusted?.Invoke();
        }
        else if (result.Status == RollingPlanChangeStatus.Conflict && result.Response is { PlanVersion: not null } stale)
        {
            // Take only the refreshed basis; the next tap is the explicit retry and nothing is applied here.
            TakeRefreshedBasis(stale);
        }

        return result;
    }

    private void TakeRefreshedBasis(RollingPlanResolutionResponse stale)
    {
        _rollingPlanVersion = stale.PlanVersion ?? _rollingPlanVersion;
        if (!string.IsNullOrWhiteSpace(stale.EvidenceFingerprint))
            _rollingEvidenceFingerprint = stale.EvidenceFingerprint;
    }

    private void NotifyPlanChangeAvailability()
    {
        OnPropertyChanged(nameof(CanMoveReadyWorkout));
        OnPropertyChanged(nameof(CanRequestReplacement));
        OnPropertyChanged(nameof(CanConfirmReplacement));
        OnPropertyChanged(nameof(HasReplacementComparison));
        OnPropertyChanged(nameof(CanRetryReplacement));
        OnPropertyChanged(nameof(ShowsConfirmReplacement));
    }

    /// <summary>Shows both plans in the same facts, only the current one when no other plan fits, or neither.</summary>
    private void ShowReplacement(RollingPlanReplacementDto? replacement)
    {
        ReplacementCurrentText = replacement is null ? string.Empty : RollingPlanChangeFlow.FactsText(replacement.Current);
        var offered = HasReplacementComparison ? replacement : null;
        ReplacementProposedText = offered is null ? string.Empty : RollingPlanChangeFlow.FactsText(offered.Proposed);
        ReplacementRemovedText = RollingPlanChangeFlow.ExerciseNames(offered?.Removed);
        ReplacementAddedText = RollingPlanChangeFlow.ExerciseNames(offered?.Added);
        IsReplacementDoseOnly = offered is { Removed.Count: 0, Added.Count: 0 };
    }

    /// <summary>Opens the move sheet for the movable workout with every date labelled.</summary>
    [RelayCommand]
    private void StartReadyMove()
    {
        if (PlanChanges is null || MovableOccurrenceId is not { } occurrenceId) return;
        _movingOccurrenceId = occurrenceId;
        ReschedulingWorkout = null;
        // On a rest day the ready card is the rest itself, so the name comes from the session that moves.
        ReschedulingWorkoutTitle = (ReadyWorkout.OccurrenceId == occurrenceId
            ? ReadyMatchedWorkout?.Title
            : OccurrenceTitle(occurrenceId)) ?? UiTextCatalog.Get("Workout_Page_PlaceholderTitle");
        _movingFromDate = ReadyWorkout.Occurrences.FirstOrDefault(item => item.OccurrenceId == occurrenceId)
            ?.LocalDate;
        OnPropertyChanged(nameof(RescheduleCurrentDayText));
        var blocked = RollingPlanChangeFlow.MoveBlockedReason(CurrentPlanBasis(), occurrenceId);
        RescheduleStatusMessage = blocked is null ? string.Empty : UiTextCatalog.Get(blocked);
        RebuildMoveDates(null);
        IsRescheduleModalVisible = true;
    }

    private void RebuildMoveDates(DateOnly? keepSelection)
    {
        if (_movingOccurrenceId is not { } occurrenceId) return;
        var basis = CurrentPlanBasis();
        var options = RollingPlanChangeFlow.MoveBlockedReason(basis, occurrenceId) is null
            ? RollingPlanChangeFlow.MoveDates(basis, occurrenceId).Select((date, column) =>
            {
                var day = date.Date.ToDateTime(TimeOnly.MinValue);
                return new RescheduleDateOption(date.Date, day.ToString("dddd", CultureInfo.CurrentCulture), DisplayFormat.DayMonth(day))
                {
                    Column = column,
                    IsAvailable = date.IsAvailable,
                    IsWarning = date.IsWarning,
                    IsCurrent = date.StatusKey == "Workout_Move_Current",
                    StatusText = UiTextCatalog.Get(date.StatusKey),
                    ChipText = UiTextCatalog.Get(date.StatusKey + "_Short")
                };
            }).ToList()
            : [];
        AvailableRescheduleDates = new ObservableCollection<RescheduleDateOption>(options);
        var selected = options.FirstOrDefault(option => option.IsAvailable && option.Date == keepSelection)
                       ?? options.FirstOrDefault(option => option is { IsAvailable: true, IsWarning: false })
                       ?? options.FirstOrDefault(option => option.IsAvailable);
        SelectedRescheduleDate = null;
        if (selected is not null)
            SelectRescheduleDate(selected);
        else if (options.Count > 0 && string.IsNullOrEmpty(RescheduleStatusMessage))
            RescheduleStatusMessage = UiTextCatalog.Get("Workout_Move_NoAvailableDay");
        ConfirmRescheduleCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Moves only this workout; a taken date refreshes the dates and keeps the plan, a lost connection
    /// keeps the selection.</summary>
    private async Task ConfirmReadyMoveAsync(Guid occurrenceId, RescheduleDateOption target)
    {
        IsRescheduleBusy = true;
        ConfirmRescheduleCommand.NotifyCanExecuteChanged();
        try
        {
            var result = await PlanChanges!.MoveAsync(CurrentPlanBasis(), occurrenceId, target.Date)
                .ConfigureAwait(true);
            switch (result.Status)
            {
                case RollingPlanChangeStatus.Saved:
                    ApplyRollingResolution(result.Response!);
                    CloseRescheduleModal();
                    PlanChangeMessage = UiTextCatalog.Format("Workout_Move_SavedFormat", ReschedulingWorkoutTitle,
                        target.DisplayText);
                    await _loadGate.RunAsync(LoadDataCoreAsync, this, true);
                    PlanAdjusted?.Invoke();
                    break;
                case RollingPlanChangeStatus.Conflict:
                    RescheduleStatusMessage = UiTextCatalog.Get("Workout_Move_Conflict");
                    await LoadRollingResolutionAsync(_loadGate.Revision).ConfigureAwait(true);
                    RebuildMoveDates(target.Date);
                    RescheduleStatusMessage = UiTextCatalog.Get("Workout_Move_Conflict");
                    break;
                case RollingPlanChangeStatus.Busy:
                    break;
                default:
                    RescheduleStatusMessage = UiTextCatalog.Get(result.Status == RollingPlanChangeStatus.Offline
                        ? "Workout_Move_Offline"
                        : result.MessageKey);
                    break;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Trace.WriteLine($"[Workout] Move failed ({exception.GetType().Name}).");
            RescheduleStatusMessage = UiTextCatalog.Get("Workout_Move_Offline");
        }
        finally
        {
            IsRescheduleBusy = false;
            ConfirmRescheduleCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Asks the server to compare the current future sessions with a replacement. Nothing is written.</summary>
    [RelayCommand]
    private async Task RequestReplacementAsync()
    {
        if (PlanChanges is null || IsReplacementBusy) return;
        ShowReplacement(null);
        ReplacementMessage = UiTextCatalog.Get("Workout_Replace_Comparing");
        IsReplacementReviewVisible = true;
        IsReplacementBusy = true;
        NotifyPlanChangeAvailability();
        try
        {
            var result = await PlanChanges.RequestReplacementAsync(CurrentPlanBasis()).ConfigureAwait(true);
            ShowReplacement(result.Response?.Replacement);
            if (result.Status == RollingPlanChangeStatus.NeedsConfirmation)
            {
                ReplacementMessage = UiTextCatalog.Get("Workout_Replace_Consequence");
            }
            else if (result.Status != RollingPlanChangeStatus.Busy)
            {
                ReplacementMessage = UiTextCatalog.Get(ReplacementMessageKey(result));
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Trace.WriteLine($"[Workout] Replacement comparison failed ({exception.GetType().Name}).");
            ReplacementMessage = UiTextCatalog.Get("Workout_Replace_Offline");
        }
        finally
        {
            IsReplacementBusy = false;
            NotifyPlanChangeAvailability();
        }
    }

    /// <summary>Confirms the compared replacement once. Failure keeps the current plan and logged work.</summary>
    [RelayCommand]
    private async Task ConfirmReplacementAsync()
    {
        if (PlanChanges is null || IsReplacementBusy || PlanChanges.PendingReplacement is null) return;
        IsReplacementBusy = true;
        NotifyPlanChangeAvailability();
        try
        {
            var result = await PlanChanges.ConfirmReplacementAsync(HasActivePlanWork).ConfigureAwait(true);
            if (result.Status == RollingPlanChangeStatus.Saved && result.Response is not null)
            {
                ApplyRollingResolution(result.Response);
                CloseReplacementReview();
                PlanChangeMessage = UiTextCatalog.Get("Workout_Replace_Saved");
                await _loadGate.RunAsync(LoadDataCoreAsync, this, true);
                PlanAdjusted?.Invoke();
                return;
            }

            if (result.Status == RollingPlanChangeStatus.Conflict)
                await LoadRollingResolutionAsync(_loadGate.Revision).ConfigureAwait(true);
            if (result.Status != RollingPlanChangeStatus.Busy)
                ReplacementMessage = UiTextCatalog.Get(ReplacementMessageKey(result));
            if (!HasReplacementComparison) ShowReplacement(result.Response?.Replacement);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Trace.WriteLine($"[Workout] Replacement failed ({exception.GetType().Name}).");
            ReplacementMessage = UiTextCatalog.Get("Workout_Replace_Offline");
        }
        finally
        {
            IsReplacementBusy = false;
            NotifyPlanChangeAvailability();
        }
    }

    /// <summary>Keeps the current plan with zero writes and closes the comparison.</summary>
    [RelayCommand]
    private void CloseReplacementReview()
    {
        PlanChanges?.KeepCurrentPlan();
        IsReplacementReviewVisible = false;
        ReplacementMessage = string.Empty;
        NotifyPlanChangeAvailability();
    }

    private static string ReplacementMessageKey(RollingPlanChangeResult result) => result.Status switch
    {
        RollingPlanChangeStatus.Offline or RollingPlanChangeStatus.Unavailable => "Workout_Replace_Offline",
        RollingPlanChangeStatus.Conflict => "Workout_Plan_Conflict",
        _ => result.MessageKey
    };
}
