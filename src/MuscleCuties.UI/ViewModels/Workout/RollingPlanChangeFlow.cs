using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.Cloud;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>How one explicit plan change ended. Only <see cref="Saved"/> means the server accepted a write.</summary>
public enum RollingPlanChangeStatus
{
    Saved,
    NeedsConfirmation,
    Busy,
    Blocked,
    Conflict,
    Offline,
    Refused,
    Unavailable
}

/// <summary>The outcome of one explicit change and the authoritative response when the server gave one.</summary>
public sealed record RollingPlanChangeResult(
    RollingPlanChangeStatus Status,
    string MessageKey,
    RollingPlanResolutionResponse? Response = null);

/// <summary>The plan the user is looking at when they ask for a change.</summary>
public sealed record RollingPlanBasis(
    DateOnly Today,
    string TimeZoneId,
    int? PlanVersion,
    string? EvidenceFingerprint,
    IReadOnlyList<RollingPlanOccurrenceDto> Occurrences,
    bool HasActiveWork);

/// <summary>One date in the move sheet with the reason it can or cannot take the workout, or a warning about it.</summary>
public sealed record RollingMoveDate(DateOnly Date, bool IsAvailable, string StatusKey, bool IsWarning = false);

/// <summary>
/// Keeps the three explicit plan changes apart: a recurring future preference, a confirmed future replacement
/// and a one-date move. Each sends one request at a time, reuses its idempotency key until the server answers,
/// and leaves the current plan untouched until an authoritative success.
/// </summary>
public sealed class RollingPlanChangeFlow(
    IRollingPlanGateway gateway,
    Func<CancellationToken, Task<Guid?>> accountIdProvider)
{
    private const int MoveWindowDays = 7;
    private readonly Dictionary<string, string> _pendingKeys = new(StringComparer.Ordinal);
    private Task<RollingPlanChangeResult>? _inFlight;
    private RollingPlanBasis? _replacementBasis;

    /// <summary>The unconfirmed replacement comparison, or null when none is open.</summary>
    public RollingPlanResolutionResponse? PendingReplacement { get; private set; }

    /// <summary>True while one change is waiting for the server.</summary>
    public bool IsBusy => _inFlight is { IsCompleted: false };

    /// <summary>Saves the recurring preference once; the active session and logged work never change.</summary>
    public Task<RollingPlanChangeResult> SaveFuturePreferenceAsync(RollingFuturePreferenceDto preference,
        RollingPlanBasis basis, CancellationToken cancellationToken = default)
    {
        var intent = "preference:" + string.Join(",", preference.AvailableWeekdays ?? []) + ":" +
            preference.SessionsPerWeek + ":" + preference.StrengthStyle;
        return RunOnceAsync(intent, (account, key) => gateway.ResolveAsync(account, Request(basis, key) with
        {
            FuturePreference = preference
        }, cancellationToken), cancellationToken, "Workout_Plan_PreferenceEffect");
    }

    /// <summary>Asks for the replacement comparison without writing. Active work blocks the request.</summary>
    public async Task<RollingPlanChangeResult> RequestReplacementAsync(RollingPlanBasis basis,
        CancellationToken cancellationToken = default)
    {
        if (basis.HasActiveWork)
            return new RollingPlanChangeResult(RollingPlanChangeStatus.Blocked, "Workout_Replace_ActiveBlocked");
        if (IsBusy) return new RollingPlanChangeResult(RollingPlanChangeStatus.Busy, string.Empty);
        PendingReplacement = null;
        _replacementBasis = null;
        var result = await RunOnceAsync("replace-preview:" + basis.PlanVersion,
            (account, key) => gateway.ResolveAsync(account, Request(basis, key) with { ReplaceFuture = true },
                cancellationToken), cancellationToken, "Workout_Replace_Consequence").ConfigureAwait(false);
        if (result.Response is { RequiresReplacementConfirmation: true } comparison &&
            result.Status is RollingPlanChangeStatus.Saved)
        {
            PendingReplacement = comparison;
            _replacementBasis = basis with { PlanVersion = comparison.PlanVersion ?? basis.PlanVersion };
            return result with { Status = RollingPlanChangeStatus.NeedsConfirmation };
        }

        return result.Status == RollingPlanChangeStatus.Saved
            ? result with { Status = RollingPlanChangeStatus.Refused, MessageKey = "Workout_Adjust_NotAvailable" }
            : result;
    }

    /// <summary>One plan in the facts both sides share, for example "3 a week" over "26–28 min".</summary>
    public static string FactsText(RollingPlanFactsDto facts) => UiTextCatalog.Format("Workout_Replace_FactsFormat",
        facts.WorkoutsPerWeek, facts.ShortestMinutes == facts.LongestMinutes ? $"{facts.LongestMinutes}"
            : $"{facts.ShortestMinutes}\u2013{facts.LongestMinutes}");

    /// <summary>The exercises that leave or join, by the names the workout shows; empty when there are none.</summary>
    public static string ExerciseNames(IReadOnlyList<string>? names) =>
        names is null ? string.Empty : string.Join(", ", names.Select(UiTextCatalog.TranslateRuntimeText));

    /// <summary>Confirms the open replacement once under the plan version it was compared against.</summary>
    public async Task<RollingPlanChangeResult> ConfirmReplacementAsync(bool hasActiveWork,
        CancellationToken cancellationToken = default)
    {
        if (IsBusy) return new RollingPlanChangeResult(RollingPlanChangeStatus.Busy, string.Empty);
        if (PendingReplacement is null || _replacementBasis is null)
            return new RollingPlanChangeResult(RollingPlanChangeStatus.Refused, "Workout_Adjust_Stale");
        if (hasActiveWork)
            return new RollingPlanChangeResult(RollingPlanChangeStatus.Blocked, "Workout_Replace_ActiveBlocked");
        var basis = _replacementBasis;
        var result = await RunOnceAsync("replace-confirm:" + basis.PlanVersion,
            (account, key) => gateway.ResolveAsync(account, Request(basis, key) with { ReplaceConfirmed = true },
                cancellationToken), cancellationToken, "Workout_Replace_Saved").ConfigureAwait(false);
        if (result.Status is RollingPlanChangeStatus.Saved or RollingPlanChangeStatus.Conflict
            or RollingPlanChangeStatus.Refused or RollingPlanChangeStatus.Blocked)
            KeepCurrentPlan();
        return result;
    }

    /// <summary>Closes the comparison with zero writes; the current plan stays.</summary>
    public void KeepCurrentPlan()
    {
        PendingReplacement = null;
        _replacementBasis = null;
    }

    /// <summary>Lists the next seven days and why each can or cannot take this one workout.</summary>
    public static IReadOnlyList<RollingMoveDate> MoveDates(RollingPlanBasis basis, Guid occurrenceId)
    {
        var source = basis.Occurrences.FirstOrDefault(item => item.OccurrenceId == occurrenceId);
        if (source is null) return [];
        return Enumerable.Range(0, MoveWindowDays).Select(offset =>
        {
            var date = basis.Today.AddDays(offset);
            if (date == source.LocalDate) return new RollingMoveDate(date, false, "Workout_Move_Current");
            // The server knows recovery and restrictions; a date it did not answer for is not offered.
            if (source.MoveDates is { } answers)
            {
                var answer = answers.FirstOrDefault(item => item.Date == date);
                return answer switch
                {
                    { BlockedReason: null } => new RollingMoveDate(date, true, "Workout_Move_Available"),
                    { BlockedReason: RollingMoveBlock.Recovery } => new RollingMoveDate(date, true, "Workout_Move_Recovery", IsWarning: true),
                    { BlockedReason: RollingMoveBlock.RestChosen } => new RollingMoveDate(date, false, "Workout_Move_RestChosen"),
                    _ => new RollingMoveDate(date, false, "Workout_Move_Taken")
                };
            }

            var taken = basis.Occurrences.Any(item => item.LocalDate == date && !item.IsRest &&
                item.OccurrenceId != occurrenceId);
            return taken
                ? new RollingMoveDate(date, false, "Workout_Move_Taken")
                : new RollingMoveDate(date, true, "Workout_Move_Available");
        }).ToArray();
    }

    /// <summary>Why this occurrence cannot move at all, or null when it can.</summary>
    public static string? MoveBlockedReason(RollingPlanBasis basis, Guid occurrenceId)
    {
        var source = basis.Occurrences.FirstOrDefault(item => item.OccurrenceId == occurrenceId);
        if (source is null || source.IsRest) return "Workout_Move_NothingToMove";
        if (source.IsStarted || source.LocalDate < basis.Today) return "Workout_Move_Started";
        return basis.HasActiveWork ? "Workout_Move_Started" : null;
    }

    /// <summary>Moves this one occurrence through the one-off route; other dates and the usual week stay.</summary>
    public Task<RollingPlanChangeResult> MoveAsync(RollingPlanBasis basis, Guid occurrenceId, DateOnly targetDate,
        CancellationToken cancellationToken = default)
    {
        var blocked = MoveBlockedReason(basis, occurrenceId);
        if (blocked is not null)
            return Task.FromResult(new RollingPlanChangeResult(RollingPlanChangeStatus.Blocked, blocked));
        var target = MoveDates(basis, occurrenceId).FirstOrDefault(date => date.Date == targetDate);
        if (target is not { IsAvailable: true })
            return Task.FromResult(new RollingPlanChangeResult(RollingPlanChangeStatus.Refused, "Workout_Move_Taken"));
        return RunOnceAsync($"move:{occurrenceId:N}:{targetDate:yyyy-MM-dd}",
            (account, key) => gateway.AdjustOccurrenceAsync(account, Request(basis, key) with
            {
                OneOffMoveOccurrenceId = occurrenceId,
                MoveTargetDate = targetDate
            }, cancellationToken), cancellationToken, "Workout_Move_Saved");
    }

    private Task<RollingPlanChangeResult> RunOnceAsync(string intent,
        Func<Guid, string, Task<RollingPlanResolutionResponse>> send, CancellationToken cancellationToken,
        string successKey)
    {
        if (IsBusy) return Task.FromResult(new RollingPlanChangeResult(RollingPlanChangeStatus.Busy, string.Empty));
        var task = SendAsync(intent, send, cancellationToken, successKey);
        _inFlight = task;
        return task;
    }

    private async Task<RollingPlanChangeResult> SendAsync(string intent,
        Func<Guid, string, Task<RollingPlanResolutionResponse>> send, CancellationToken cancellationToken,
        string successKey)
    {
        await Task.Yield();
        var account = await accountIdProvider(cancellationToken).ConfigureAwait(false) ?? Guid.Empty;
        if (account == Guid.Empty)
            return new RollingPlanChangeResult(RollingPlanChangeStatus.Unavailable, "Workout_Adjust_SaveFailed");
        if (!_pendingKeys.TryGetValue(intent, out var key))
        {
            key = Guid.NewGuid().ToString("N");
            _pendingKeys[intent] = key;
        }

        RollingPlanResolutionResponse response;
        try
        {
            response = await send(account, key).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or TimeoutException
                                              or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new RollingPlanChangeResult(RollingPlanChangeStatus.Offline, "Workout_Plan_Offline");
        }

        var result = Classify(response, successKey);
        if (result.Status != RollingPlanChangeStatus.Offline)
            _pendingKeys.Remove(intent);
        return result;
    }

    /// <summary>Sorts a server answer into saved, stale, offline, safety hold or refusal.</summary>
    public static RollingPlanChangeResult Classify(RollingPlanResolutionResponse response, string successKey)
    {
        var reasons = response.ReasonCodes ?? [];
        if (response.Outcome == RollingPlanResolutionOutcome.ServiceUnavailable)
            return new RollingPlanChangeResult(RollingPlanChangeStatus.Offline, "Workout_Plan_Offline", response);
        if (response.DiagnosticCode.StartsWith("RollingPlanStale", StringComparison.Ordinal) ||
            response.DiagnosticCode == RollingPlanDiagnosticCode.IdempotencyKeyReused ||
            reasons.Any(reason => reason is RollingPlanReason.StaleEvidenceVersion or
                RollingPlanReason.StaleCatalogVersion or RollingPlanReason.StaleSafetyVersion or
                RollingPlanReason.MoveTargetUnavailable))
            return new RollingPlanChangeResult(RollingPlanChangeStatus.Conflict, "Workout_Plan_Conflict", response);
        if (response.RequiresSafetyReview || reasons.Contains(RollingPlanReason.SafetyReviewRequired))
            return new RollingPlanChangeResult(RollingPlanChangeStatus.Blocked, "Workout_Adjust_OnHold", response);
        if (reasons.Contains(RollingPlanReason.NoDifferentPlan))
            return new RollingPlanChangeResult(RollingPlanChangeStatus.Refused, "Workout_Replace_BestFit", response);
        // Without a plan there is no workout to keep, so a refusal names the setup change instead.
        if (FirstSetupCopy.IsNeeded(response))
            return new RollingPlanChangeResult(RollingPlanChangeStatus.Refused,
                FirstSetupCopy.BodyKey(response.Setup), response);
        if (reasons.Contains(RollingPlanReason.NoSafeOpportunity))
            return new RollingPlanChangeResult(RollingPlanChangeStatus.Refused,
                "Workout_Rolling_Reason_NoSafeOpportunity", response);
        if (reasons.Contains(RollingPlanReason.OccurrenceNotMovable))
            return new RollingPlanChangeResult(RollingPlanChangeStatus.Blocked, "Workout_Move_Started", response);
        if (response.Outcome is RollingPlanResolutionOutcome.Ready or RollingPlanResolutionOutcome.Adapted
            or RollingPlanResolutionOutcome.Rest)
            return new RollingPlanChangeResult(RollingPlanChangeStatus.Saved, successKey, response);
        return new RollingPlanChangeResult(RollingPlanChangeStatus.Refused, "Workout_Adjust_NotAvailable", response);
    }

    private ResolveWorkoutPlanRequest Request(RollingPlanBasis basis, string key) =>
        RollingPlanUiCopy.Request(key, basis.Today, basis.TimeZoneId, basis.PlanVersion,
            evidenceFingerprint: basis.EvidenceFingerprint);
}
