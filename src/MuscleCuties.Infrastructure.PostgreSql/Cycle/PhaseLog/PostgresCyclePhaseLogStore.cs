using System.Data;
using System.Diagnostics;
using MuscleCuties.Core.Domain.Cycle;
using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.UseCases.Features.Cycle.Contracts;
using MuscleCuties.UseCases.Features.Cycle.History;
using MuscleCuties.UseCases.Features.Cycle.PhaseLog;

namespace MuscleCuties.Infrastructure.PostgreSql.Cycle.PhaseLog;

/// <summary>
/// Writes a manual phase edit and its profile/cycle alignment atomically. LoggedAt is UTC midnight
/// for LocalDate; LocalDate is the authoritative user-calendar value and never passes through a timezone.
/// </summary>
public sealed class PostgresCyclePhaseLogStore(PostgresDbContext db, TimeProvider timeProvider) : ICyclePhaseLogStore
{
    private const int MinimumSupportedYear = 1970;
    private const int MaximumSupportedYear = 2100;
    private const int DefaultCycleLength = 28;
    private const int UnknownCycleLength = 0;
    private const long OwnerEditLockSalt = 741092;
    private const int MaximumNoteLength = 1000;

    /// <summary>Saves one day's phase log, aligning the cycle it belongs to.</summary>
    public async Task<SaveCyclePhaseLogOutput> UpsertAsync(
        SaveCyclePhaseLogInput input,
        CancellationToken cancellationToken)
    {
        if (input is null)
            return Invalid();

        MuscleCuties.Core.Models.Enums.Cycle.CyclePhase phase;
        MuscleCuties.Core.Models.Enums.Cycle.FlowIntensity? flowIntensity;
        try
        {
            phase = CycleContractMapper.ToCore(input.Phase);
            flowIntensity = input.FlowIntensity is { } requestedFlow
                ? CycleContractMapper.ToCore(requestedFlow)
                : null;
        }
        catch (ArgumentOutOfRangeException)
        {
            return Invalid();
        }

        if (!Guid.TryParse(input.OwnerId, out var ownerId) || ownerId == Guid.Empty ||
            !IsSupportedDate(input.LocalDate) ||
            !(IsKnownPhase(phase) || (phase == CyclePhase.Unknown && flowIntensity.HasValue && input.IsPeriodStart != true)) ||
            (flowIntensity is { } flow && !Enum.IsDefined(flow)))
            return Invalid();

        var normalizedNote = NormalizeNote(input.Note);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(db, ownerId, cancellationToken).ConfigureAwait(false);
            await WorkoutSessionAccountLock.AcquireAsync(db, ownerId, cancellationToken).ConfigureAwait(false);
            await LockOwnerEditAsync(ownerId, cancellationToken).ConfigureAwait(false);

            try
            {
                if (phase == CyclePhase.Unknown)
                {
                    await SaveFlowAloneAsync(ownerId, input.LocalDate, flowIntensity!.Value, cancellationToken)
                        .ConfigureAwait(false);
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return new SaveCyclePhaseLogOutput(SaveCyclePhaseLogOutcomeKind.Saved);
                }

                var profile = await db.UserProfiles.SingleOrDefaultAsync(row => row.UserId == ownerId, cancellationToken)
                    .ConfigureAwait(false);
                var cycles = await db.CycleLogs.Where(row => row.UserId == ownerId)
                    .OrderBy(row => row.StartDate).ThenBy(row => row.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
                var logs = await db.CyclePhaseLogs.Where(row => row.UserId == ownerId)
                    .OrderBy(row => row.LocalDate).ThenBy(row => row.Id).ToListAsync(cancellationToken).ConfigureAwait(false);

                var estimates = phase == CyclePhase.Menstrual
                    ? ReplacedEstimates(input.LocalDate, input.IsPeriodStart == true, cycles, logs)
                    : [];
                cycles.RemoveAll(estimates.Contains);

                // Read against the cycle as she saw it, before a new start splits it.
                var opened = cycles.LastOrDefault(item => item.StartDate < input.LocalDate);
                var later = opened is null ? [] : logs.Where(item => item.Phase.Length > 0 && item.LocalDate > input.LocalDate &&
                    (opened.EndDate is null || item.LocalDate < opened.EndDate)).ToList();
                var openedLogs = opened is null ? [] : logs.Where(item => item.LocalDate >= opened.StartDate &&
                    (opened.EndDate is null || item.LocalDate < opened.EndDate)).ToList();
                var corrected = later.Where(item => IsCorrection(item, openedLogs, opened!.StartDate, cycles, profile)).ToHashSet();

                var cycle = AlignCycle(ownerId, phase, input.LocalDate, input.IsPeriodStart == true, cycles, profile);
                if (cycle is null)
                {
                    await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    return Invalid();
                }
                var row = logs.SingleOrDefault(item => item.LocalDate == input.LocalDate) ??
                          AddLog(ownerId, input.LocalDate);

                row.CycleLogId = cycle.Id;
                row.Phase = phase.ToString();
                if (db.Entry(cycle).State == EntityState.Added)
                {
                    await AdoptStrayLogsAsync(cycle, opened, cycles, logs, cancellationToken).ConfigureAwait(false);
                    var known = logs.Contains(row) ? logs : [.. logs, row];
                    RestateEstimates([.. later.Where(item => cycle.EndDate is null || item.LocalDate < cycle.EndDate)],
                        corrected, cycle, [.. cycles, cycle], known, profile);
                }
                if (estimates.Count > 0)
                    await ReplaceEstimatesAsync(estimates, cycle, row, cycles, logs, profile, cancellationToken)
                        .ConfigureAwait(false);
                if (profile is not null)
                {
                    var phaseValue = logs.LastOrDefault(item => item.LocalDate > input.LocalDate && item.Phase.Length > 0)?.Phase
                                     ?? phase.ToString();
                    if (profile.CurrentCyclePhase != phaseValue)
                    {
                        profile.CurrentCyclePhase = phaseValue;
                        profile.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
                    }
                }
                if (flowIntensity.HasValue)
                    row.FlowIntensity = flowIntensity.Value.ToString();
                // Older clients sent the start note with every flow; only the first day of a cycle may keep it.
                row.Note = cycle.StartDate != input.LocalDate &&
                           string.Equals(normalizedNote, CyclePeriodStartRule.StartNote, StringComparison.OrdinalIgnoreCase)
                    ? null
                    : normalizedNote;
                row.CreatedAt = timeProvider.GetUtcNow().UtcDateTime;
                await PostgresCycleReadinessReconciler.MarkPendingAsync(db, ownerId, cancellationToken).ConfigureAwait(false);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                if (estimates.Count > 0)
                {
                    // Deleted only once nothing points at them, as the restricted keys require.
                    db.CycleLogs.RemoveRange(estimates);
                    await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                await PostgresCycleReadinessReconciler.TryReconcileAfterWriteAsync(db, ownerId,
                    timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                return new SaveCyclePhaseLogOutput(SaveCyclePhaseLogOutcomeKind.Saved);
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException pgException)
            {
                Trace.WriteLine($"PostgresCyclePhaseLogStore: write conflict (SqlState={pgException.SqlState}).");
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new SaveCyclePhaseLogOutput(SaveCyclePhaseLogOutcomeKind.Conflict);
            }
        }).ConfigureAwait(false);
    }

    /// <summary>Records a flow with no phase to go with it. The row has no phase and no cycle, so no read takes it for
    /// either; a day that already has a phase keeps it. Clearing removes a row that held nothing else.</summary>
    private async Task SaveFlowAloneAsync(Guid ownerId, DateOnly localDate, FlowIntensity flow,
        CancellationToken cancellationToken)
    {
        var row = await db.CyclePhaseLogs.SingleOrDefaultAsync(item => item.UserId == ownerId && item.LocalDate == localDate,
            cancellationToken).ConfigureAwait(false);
        if (flow != FlowIntensity.None)
            (row ?? AddLog(ownerId, localDate)).FlowIntensity = flow.ToString();
        else if (row is { Phase.Length: 0, Note: null })
            db.CyclePhaseLogs.Remove(row);
        else if (row is not null)
            row.FlowIntensity = null;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A new row for the day, still without a phase.</summary>
    private CyclePhaseLogRecord AddLog(Guid ownerId, DateOnly localDate)
    {
        var row = new CyclePhaseLogRecord
        {
            Id = Guid.NewGuid(),
            UserId = ownerId,
            LocalDate = localDate,
            LoggedAt = UtcMidnight(localDate),
            CreatedAt = timeProvider.GetUtcNow().UtcDateTime
        };
        db.CyclePhaseLogs.Add(row);
        return row;
    }

    /// <summary>Removes the start on a day in one serializable transaction. Its days join the previous cycle. Without a
    /// previous cycle the logs move to the next one, or to a holder row that no read treats as a cycle, because a symptom
    /// cannot exist without a row in the cycle table.</summary>
    public async Task<SaveCyclePhaseLogOutput> RemoveStartAsync(
        Guid ownerId, DateOnly localDate, CancellationToken cancellationToken)
    {
        if (ownerId == Guid.Empty || !IsSupportedDate(localDate))
            return Invalid();

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(db, ownerId, cancellationToken).ConfigureAwait(false);
            await WorkoutSessionAccountLock.AcquireAsync(db, ownerId, cancellationToken).ConfigureAwait(false);
            await LockOwnerEditAsync(ownerId, cancellationToken).ConfigureAwait(false);

            var cycles = await db.CycleLogs.Where(row => row.UserId == ownerId)
                .OrderBy(row => row.StartDate).ThenBy(row => row.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            var removed = cycles.Where(row => row.StartDate == localDate).ToList();
            if (removed.Count == 0)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new SaveCyclePhaseLogOutput(SaveCyclePhaseLogOutcomeKind.Saved);
            }

            var profile = await db.UserProfiles.SingleOrDefaultAsync(row => row.UserId == ownerId, cancellationToken)
                .ConfigureAwait(false);
            var logs = await db.CyclePhaseLogs.Where(row => row.UserId == ownerId)
                .OrderBy(row => row.LocalDate).ThenBy(row => row.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            var removedIds = removed.Select(row => row.Id).ToList();
            var symptoms = await db.SymptomLogs.Where(row => row.UserId == ownerId && removedIds.Contains(row.CycleLogId))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var moved = logs.Where(row => row.CycleLogId is { } id && removedIds.Contains(id)).ToList();
            // Read against the cycle as she saw it, before anything moves.
            var corrections = moved.Where(row => IsCorrection(row, moved, localDate, cycles, profile)).ToHashSet();

            var startLog = moved.FirstOrDefault(row => row.LocalDate == localDate);
            if (startLog is not null && string.Equals(startLog.Note, CyclePeriodStartRule.StartNote, StringComparison.OrdinalIgnoreCase))
                startLog.Note = null;
            if (startLog is { FlowIntensity: null, Note: null } && !corrections.Contains(startLog))
            {
                // The entry held the start mark and nothing else.
                db.CyclePhaseLogs.Remove(startLog);
                logs.Remove(startLog);
                moved.Remove(startLog);
            }

            cycles.RemoveAll(removed.Contains);
            var previous = cycles.LastOrDefault(row => row.StartDate < localDate);
            var next = cycles.FirstOrDefault(row => row.StartDate > localDate);
            if (previous is not null)
            {
                previous.EndDate = next?.StartDate ?? removed[^1].EndDate;
                previous.CycleLength = next is null
                    ? UnknownCycleLength
                    : next.StartDate.DayNumber - previous.StartDate.DayNumber;
                RestateEstimates(moved, corrections, previous, cycles, logs, profile);
            }

            if (moved.Count > 0 || symptoms.Count > 0)
            {
                var target = previous ?? next ?? await GetOrAddHolderAsync(db, ownerId, localDate,
                    timeProvider.GetUtcNow().UtcDateTime, cancellationToken).ConfigureAwait(false);
                foreach (var row in moved) row.CycleLogId = target.Id;
                foreach (var row in symptoms) row.CycleLogId = target.Id;
            }

            if (profile is not null)
            {
                var phaseValue = cycles.Count == 0 ? null : logs.LastOrDefault(row => row.Phase.Length > 0)?.Phase;
                if (profile.CurrentCyclePhase != phaseValue)
                {
                    profile.CurrentCyclePhase = phaseValue;
                    profile.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
                }
            }

            await PostgresCycleReadinessReconciler.MarkPendingAsync(db, ownerId, cancellationToken).ConfigureAwait(false);
            // The logs leave the cycle before it goes, as their restricted keys require.
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            db.CycleLogs.RemoveRange(removed);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            await PostgresCycleReadinessReconciler.TryReconcileAfterWriteAsync(db, ownerId,
                timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            return new SaveCyclePhaseLogOutput(SaveCyclePhaseLogOutcomeKind.Saved);
        }).ConfigureAwait(false);
    }

    /// <summary>Whether a log of the removed cycle is her own correction, not a repeat of what that start implied.</summary>
    private static bool IsCorrection(CyclePhaseLogRecord row, IReadOnlyList<CyclePhaseLogRecord> cycleLogs, DateOnly start,
        IReadOnlyList<CycleLogRecord> cycles, UserProfileRecord? profile)
    {
        var length = Estimate(row.LocalDate, cycles, cycleLogs, profile).PredictedCycleLength;
        var observations = Observations(cycleLogs);
        var log = observations.Find(item => DateOnly.FromDateTime(item.LoggedAt) == row.LocalDate);
        return log != default && CyclePhaseAnchorRule.IsCorrection(log, observations, start.ToDateTime(TimeOnly.MinValue), length);
    }

    /// <summary>Gives the logs that only repeated the estimate of their old cycle the phase their day has in the cycle they
    /// join, so they do not pull its later days. Bleeding in the first ten days is menstrual.</summary>
    private static void RestateEstimates(IReadOnlyList<CyclePhaseLogRecord> moved, IReadOnlySet<CyclePhaseLogRecord> corrections,
        CycleLogRecord joined, IReadOnlyList<CycleLogRecord> cycles, IReadOnlyList<CyclePhaseLogRecord> logs,
        UserProfileRecord? profile)
    {
        foreach (var row in moved.Where(row => !corrections.Contains(row)))
        {
            var bleeds = row.FlowIntensity is nameof(FlowIntensity.Light) or nameof(FlowIntensity.Medium) or nameof(FlowIntensity.Heavy);
            if ((bleeds || row.Phase == nameof(CyclePhase.Menstrual)) && CyclePeriodStartRule.ContinuesCycle(
                    joined.StartDate, joined.EndDate, row.LocalDate, isExplicitStart: false))
            {
                row.Phase = nameof(CyclePhase.Menstrual);
                continue;
            }
            var phase = Estimate(row.LocalDate, cycles, logs.Where(item => item != row), profile).CurrentPhase;
            if (phase != CyclePhase.Unknown)
                row.Phase = phase.ToString();
        }
    }

    /// <summary>The shared estimate for a day, from rows already loaded.</summary>
    private static CyclePredictionEstimate Estimate(DateOnly date, IEnumerable<CycleLogRecord> cycles,
        IEnumerable<CyclePhaseLogRecord> logs, UserProfileRecord? profile) =>
        CycleHistoryUseCase.Estimate(new CyclePredictionInputs(
            [.. cycles.Where(row => row.StartDate <= date).Select(row =>
                new UseCases.Features.Cycle.History.CycleObservation(row.Id, row.StartDate, row.EndDate, row.CycleLength))],
            profile?.CycleLength,
            [.. logs.Where(row => row.LocalDate <= date).Select(row => new CycleManualPhaseLog(row.Phase, row.LocalDate))]), date);

    /// <summary>Stored logs as the observations the phase rules read.</summary>
    private static List<CyclePhaseObservation> Observations(IEnumerable<CyclePhaseLogRecord> logs) =>
        CycleHistoryUseCase.ToPhaseObservations(logs.Select(row => new CycleManualPhaseLog(row.Phase, row.LocalDate)));

    /// <summary>Gives a new cycle the logs of its own days: those of the cycle it splits, and those a removed start had left
    /// with a later cycle or a holder.</summary>
    private async Task AdoptStrayLogsAsync(CycleLogRecord cycle, CycleLogRecord? opened, IReadOnlyList<CycleLogRecord> cycles,
        IReadOnlyList<CyclePhaseLogRecord> logs, CancellationToken cancellationToken)
    {
        var holder = await FindHolderAsync(db, cycle.UserId, cancellationToken).ConfigureAwait(false);
        var strayIds = cycles.Where(row => row.StartDate > cycle.StartDate).Select(row => row.Id).ToList();
        if (holder is not null) strayIds.Add(holder.Id);
        if (opened is not null) strayIds.Add(opened.Id);
        if (strayIds.Count == 0) return;

        var symptoms = await db.SymptomLogs.Where(row => row.UserId == cycle.UserId && strayIds.Contains(row.CycleLogId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        bool Covers(DateOnly date) => date >= cycle.StartDate && (cycle.EndDate is null || date < cycle.EndDate);
        foreach (var row in logs.Where(row => row.CycleLogId is { } id && strayIds.Contains(id) && Covers(row.LocalDate)))
            row.CycleLogId = cycle.Id;
        foreach (var row in symptoms.Where(row => Covers(row.Date)))
            row.CycleLogId = cycle.Id;
    }

    /// <summary>The cycles a first period start replaces: those guessed from a phase, at sign-up or later. Empty when the
    /// day starts no new cycle, or when any cycle was observed, so real history is never dropped.</summary>
    private static List<CycleLogRecord> ReplacedEstimates(DateOnly localDate, bool isExplicitStart,
        IReadOnlyList<CycleLogRecord> cycles, IReadOnlyList<CyclePhaseLogRecord> logs)
    {
        var real = cycles.Where(row => row.CycleLength != CycleLogRecord.RemovedStartLength).ToList();
        var previous = real.LastOrDefault(row => row.StartDate < localDate);
        if (real.Any(row => row.StartDate == localDate) || previous is not null && CyclePeriodStartRule.ContinuesCycle(
                previous.StartDate, previous.EndDate, localDate, isExplicitStart))
            return [];

        bool IsEstimate(CycleLogRecord cycle)
        {
            var own = logs.Where(row => row.CycleLogId == cycle.Id && row.Phase.Length > 0).ToList();
            return own.Count > 0 && own.All(row => row.Phase != nameof(CyclePhase.Menstrual) ||
                                                   row.Note == CyclePeriodStartRule.OnboardingNote);
        }

        return real.All(IsEstimate) ? real : [];
    }

    /// <summary>Moves what the guessed cycles held to the observed one and restates the later guesses against it.</summary>
    private async Task ReplaceEstimatesAsync(List<CycleLogRecord> estimates, CycleLogRecord cycle, CyclePhaseLogRecord saved,
        IReadOnlyList<CycleLogRecord> cycles, IReadOnlyList<CyclePhaseLogRecord> logs, UserProfileRecord? profile,
        CancellationToken cancellationToken)
    {
        var ids = estimates.Select(row => row.Id).ToList();
        var moved = logs.Where(row => row != saved && row.CycleLogId is { } id && ids.Contains(id)).ToList();
        foreach (var row in moved) row.CycleLogId = cycle.Id;
        var symptoms = await db.SymptomLogs.Where(row => row.UserId == cycle.UserId && ids.Contains(row.CycleLogId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var row in symptoms) row.CycleLogId = cycle.Id;
        RestateEstimates([.. moved.Where(row => row.Phase.Length > 0 && row.LocalDate > saved.LocalDate)],
            new HashSet<CyclePhaseLogRecord>(), cycle, [.. cycles, cycle],
            logs.Contains(saved) ? logs : [.. logs, saved], profile);
    }

    /// <summary>Finds the cycle a phase log belongs to, creating it when needed.</summary>
    private CycleLogRecord? AlignCycle(
        Guid ownerId,
        CyclePhase phase,
        DateOnly localDate,
        bool isExplicitStart,
        List<CycleLogRecord> cycles,
        UserProfileRecord? profile)
    {
        if (phase == CyclePhase.Menstrual)
        {
            var existingStart = cycles.FirstOrDefault(row => row.StartDate == localDate);
            if (existingStart is not null)
                return existingStart;

            var previousCycle = cycles.Where(row => row.StartDate < localDate)
                .OrderByDescending(row => row.StartDate).FirstOrDefault();
            if (previousCycle is not null && CyclePeriodStartRule.ContinuesCycle(
                    previousCycle.StartDate, previousCycle.EndDate, localDate, isExplicitStart))
                return previousCycle;

            var nextCycle = cycles.Where(row => row.StartDate > localDate)
                .OrderBy(row => row.StartDate).FirstOrDefault();
            if (previousCycle is not null && (previousCycle.EndDate is null || previousCycle.EndDate.Value > localDate))
            {
                previousCycle.EndDate = localDate;
                previousCycle.CycleLength = localDate.DayNumber - previousCycle.StartDate.DayNumber;
            }

            var created = NewCycle(ownerId, localDate, nextCycle?.StartDate);
            db.CycleLogs.Add(created);
            return created;
        }

        var containingCycle = cycles.Where(row => row.StartDate <= localDate && (row.EndDate is null || localDate < row.EndDate.Value))
            .OrderByDescending(row => row.StartDate).FirstOrDefault();
        if (containingCycle is not null)
            return containingCycle;

        var latestCycleLength = cycles.OrderByDescending(row => row.StartDate).Select(row => row.CycleLength).FirstOrDefault();
        var predictedLength = CyclePhaseRule.NormalizeCycleLength(
            profile?.CycleLength is > 0 ? profile.CycleLength : latestCycleLength is > 0 ? latestCycleLength : DefaultCycleLength);
        var inferredStart = CyclePhaseRule.GetImpliedCycleStart(phase, localDate, predictedLength);
        if (!IsSupportedDate(inferredStart))
            return null;
        var next = cycles.Where(row => row.StartDate > localDate).OrderBy(row => row.StartDate).FirstOrDefault();
        var inferredCycle = NewCycle(ownerId, inferredStart, next?.StartDate);
        db.CycleLogs.Add(inferredCycle);
        return inferredCycle;
    }

    /// <summary>The account's holder row, or null when nothing was ever logged without a cycle.</summary>
    private static Task<CycleLogRecord?> FindHolderAsync(PostgresDbContext db, Guid ownerId,
        CancellationToken cancellationToken) =>
        db.CycleLogs.IgnoreQueryFilters().FirstOrDefaultAsync(row => row.UserId == ownerId &&
            row.CycleLength == CycleLogRecord.RemovedStartLength, cancellationToken);

    /// <summary>The row that keeps logs no cycle covers, added when the account has none. The caller holds the account lock.
    /// A later cycle takes the logs of its own days from it.</summary>
    internal static async Task<CycleLogRecord> GetOrAddHolderAsync(PostgresDbContext db, Guid ownerId, DateOnly date,
        DateTime createdAt, CancellationToken cancellationToken)
    {
        var holder = await FindHolderAsync(db, ownerId, cancellationToken).ConfigureAwait(false);
        if (holder is not null) return holder;
        holder = new CycleLogRecord
        {
            Id = Guid.NewGuid(),
            UserId = ownerId,
            StartDate = date,
            EndDate = date,
            CycleLength = CycleLogRecord.RemovedStartLength,
            CreatedAt = createdAt
        };
        db.CycleLogs.Add(holder);
        return holder;
    }

    /// <summary>The cycle row a first phase log needs, created with the default length and no end.</summary>
    private CycleLogRecord NewCycle(Guid ownerId, DateOnly start, DateOnly? nextStart) => new()
    {
        Id = Guid.NewGuid(),
        UserId = ownerId,
        StartDate = start,
        EndDate = nextStart,
        CycleLength = nextStart is { } next ? next.DayNumber - start.DayNumber : UnknownCycleLength,
        CreatedAt = timeProvider.GetUtcNow().UtcDateTime
    };

    /// <summary>Takes the owner's edit lock so phase writes stay ordered.</summary>
    private Task<int> LockOwnerEditAsync(Guid ownerId, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({ownerId.ToString("D")}, {OwnerEditLockSalt}))",
            cancellationToken);

    /// <summary>True when the date is inside the supported range.</summary>
    private static bool IsSupportedDate(DateOnly value) => value.Year >= MinimumSupportedYear && value.Year <= MaximumSupportedYear;
    /// <summary>True when the value names a real phase.</summary>
    private static bool IsKnownPhase(CyclePhase value) => Enum.IsDefined(value) && value != CyclePhase.Unknown;
    /// <summary>UTC midnight of a local date.</summary>
    private static DateTime UtcMidnight(DateOnly date) => DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
    /// <summary>The result that reports invalid input.</summary>
    private static SaveCyclePhaseLogOutput Invalid() => new(SaveCyclePhaseLogOutcomeKind.InvalidInput);

    /// <summary>A note trimmed and reduced to null when empty, so the column has one representation of "no note".</summary>
    private static string? NormalizeNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note))
            return null;
        var trimmed = note.Trim();
        return trimmed.Length <= MaximumNoteLength ? trimmed : trimmed[..MaximumNoteLength];
    }

}
