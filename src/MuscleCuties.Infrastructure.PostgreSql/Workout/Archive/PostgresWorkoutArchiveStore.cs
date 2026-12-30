using System.Diagnostics;
using System.Globalization;
using MuscleCuties.Core.Domain.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Archive;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.Archive;

/// <summary>The training archive: performed sessions and their sets, read by date range in the account's own zone.</summary>
public sealed class PostgresWorkoutArchiveStore(PostgresDbContext dbContext) : IServerWorkoutArchiveStore
{
    private const int PrimaryExerciseSummaryCount = 4;
    private const int MinValidYear = 1;
    private const int MaxValidYear = 9998;
    private const int MinValidMonth = 0;
    private const int MaxValidMonth = 12;
    private const string RecordedSetsDetailKind = "recordedSets";
    private const string NoSetDetailsDetailKind = "noSetDetails";
    private const string RecordedWallTimePrecision = "recordedWallTime";

    /// <summary>The user's workout history.</summary>
    public async Task<IReadOnlyList<WorkoutArchiveSummaryDto>> GetWorkoutHistoryAsync(
        Guid userId,
        int limit,
        int offset,
        CancellationToken cancellationToken = default) =>
        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken)
                .ConfigureAwait(false);

            var accountZone = await LoadAccountTimeZoneAsync(userId, cancellationToken).ConfigureAwait(false);
            var sessions = await dbContext.WorkoutSessionLogs.AsNoTracking()
                .Where(w => w.UserId == userId && !w.IsDeleted && w.CompletedAt != null)
                .OrderByDescending(w => w.StartedAt)
                .ThenByDescending(w => w.Id)
                .Skip(offset)
                .Take(limit)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var summaries = await BuildSummariesAsync(dbContext, userId, sessions, accountZone, cancellationToken)
                .ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return summaries;
        }).ConfigureAwait(false);

    /// <summary>The workout history for a month.</summary>
    public async Task<IReadOnlyList<WorkoutArchiveSummaryDto>> GetWorkoutHistoryByMonthAsync(
        Guid userId,
        int year,
        int month,
        int limit = 100,
        int offset = 0,
        CancellationToken cancellationToken = default) =>
        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken)
                .ConfigureAwait(false);

            var accountZone = await LoadAccountTimeZoneAsync(userId, cancellationToken).ConfigureAwait(false);
            var (start, end) = GetHistoryDateRange(year, month, accountZone);
            var sessions = await dbContext.WorkoutSessionLogs.AsNoTracking()
                .Where(w => w.UserId == userId && !w.IsDeleted && w.CompletedAt != null && w.StartedAt >= start && w.StartedAt < end)
                .OrderByDescending(w => w.StartedAt)
                .ThenByDescending(w => w.Id)
                .Skip(offset)
                .Take(limit)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var summaries = await BuildSummariesAsync(dbContext, userId, sessions, accountZone, cancellationToken)
                .ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return summaries;
        }).ConfigureAwait(false);

    /// <summary>One archived session's detail.</summary>
    public async Task<WorkoutArchiveDetailDto?> GetWorkoutSessionDetailAsync(
        Guid userId,
        Guid sessionId,
        CancellationToken cancellationToken = default) =>
        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(
                    System.Data.IsolationLevel.RepeatableRead, cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken)
                .ConfigureAwait(false);

            var session = await dbContext.WorkoutSessionLogs.AsNoTracking()
                .SingleOrDefaultAsync(w => w.UserId == userId && w.Id == sessionId && !w.IsDeleted && w.CompletedAt != null, cancellationToken)
                .ConfigureAwait(false);

            if (session is null)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return null;
            }

            var sets = await dbContext.ExerciseSetLogs.AsNoTracking()
                .Where(s => s.UserId == userId && s.WorkoutSessionLogId == sessionId && !s.IsDeleted)
                // Time first: exercises read in the order they were done, not by name.
                .OrderBy(s => s.CreatedAt)
                .ThenBy(s => s.SetNumber)
                .Select(s => new WorkoutExerciseSetDto(
                    s.Id,
                    s.WorkoutSessionLogId,
                    s.ExerciseId,
                    s.ExerciseName,
                    s.SetNumber,
                    (double)s.WeightKg,
                    s.RepsCompleted,
                    s.Rpe.HasValue ? (double)s.Rpe.Value : null,
                    s.IsWarmup,
                    s.RestTimeSeconds))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            // A stored set id can be a public id (live writer) or a definition id (completion writer). The recorded
            // name decides which reading is proven, and an unproven set carries no public id.
            var identity = await ExerciseIdentityLoader.LoadAsync(dbContext, cancellationToken).ConfigureAwait(false);
            var storedIds = sets.Select(set => int.TryParse(set.ExerciseId, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                ? id : (int?)null).Where(id => id is not null).Select(id => id!.Value).Distinct().ToArray();
            var definitionNames = storedIds.Length == 0 ? new Dictionary<int, string>()
                : await dbContext.WorkoutExerciseDefinitions.AsNoTracking().Where(row => storedIds.Contains(row.Id))
                    .ToDictionaryAsync(row => row.Id, row => row.Name, cancellationToken).ConfigureAwait(false);
            sets = sets.Select(set => set with
            {
                PublicExerciseId = int.TryParse(set.ExerciseId, NumberStyles.None, CultureInfo.InvariantCulture, out var stored)
                    ? identity.PublicIdForRecordedStoredId(stored, set.ExerciseName,
                        definitionNames.GetValueOrDefault(stored) is { } name ? name : null)
                    : null
            }).ToList();

            var accountZone = await LoadAccountTimeZoneAsync(userId, cancellationToken).ConfigureAwait(false);
            var names = await LoadSessionNamesAsync(dbContext, userId, [session], cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            var detailKind = sets.Count > 0 ? RecordedSetsDetailKind : NoSetDetailsDetailKind;
            return new WorkoutArchiveDetailDto(
                session.Id,
                SessionDisplayNames.Resolve(session.WorkoutName, session.PlannedWorkoutDayId, names),
                DateTime.SpecifyKind(session.StartedAt, DateTimeKind.Utc),
                session.CompletedAt.HasValue ? DateTime.SpecifyKind(session.CompletedAt.Value, DateTimeKind.Utc) : null,
                session.TotalDurationSeconds,
                (double)Math.Round(session.TotalVolumeKg, 1),
                session.Notes,
                session.RpeRating,
                sets,
                detailKind,
                RecordedWallTimePrecision)
            {
                DistanceKm = session.DistanceKm,
                AccountLocalStartedAt = ToLocalStart(session.StartedAt, accountZone)
            };
        }).ConfigureAwait(false);

    /// <summary>Updates a session's notes and effort.</summary>
    public async Task<bool> UpdateWorkoutSessionNotesAsync(
        Guid userId,
        Guid sessionId,
        string notes,
        int? rpe,
        CancellationToken cancellationToken = default) =>
        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken)
                .ConfigureAwait(false);
            await WorkoutSessionAccountLock.AcquireAsync(dbContext, userId, cancellationToken).ConfigureAwait(false);

            var session = await dbContext.WorkoutSessionLogs
                .SingleOrDefaultAsync(w => w.UserId == userId && w.Id == sessionId && !w.IsDeleted && w.CompletedAt != null, cancellationToken)
                .ConfigureAwait(false);

            if (session is null)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return false;
            }

            session.Notes = notes;
            session.RpeRating = rpe;
            session.UpdatedAt = DateTime.UtcNow;

            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);

    /// <summary>Updates one archived exercise set.</summary>
    public async Task<bool> UpdateExerciseSetAsync(
        Guid userId,
        Guid setId,
        double weightKg,
        int repsCompleted,
        CancellationToken cancellationToken = default) =>
        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken)
                .ConfigureAwait(false);
            await WorkoutSessionAccountLock.AcquireAsync(dbContext, userId, cancellationToken).ConfigureAwait(false);

            var set = await dbContext.ExerciseSetLogs
                .SingleOrDefaultAsync(s => s.UserId == userId && s.Id == setId && !s.IsDeleted, cancellationToken)
                .ConfigureAwait(false);

            if (set is null)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return false;
            }

            var session = await dbContext.WorkoutSessionLogs
                .SingleOrDefaultAsync(w => w.UserId == userId && w.Id == set.WorkoutSessionLogId &&
                    !w.IsDeleted && w.CompletedAt != null, cancellationToken)
                .ConfigureAwait(false);
            if (session is null)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return false;
            }

            var nowUtc = DateTime.UtcNow;
            set.WeightKg = (decimal)weightKg;
            set.RepsCompleted = repsCompleted;
            set.UpdatedAt = nowUtc;
            var workingSets = await dbContext.ExerciseSetLogs
                .Where(s => s.UserId == userId && s.WorkoutSessionLogId == session.Id && !s.IsDeleted && !s.IsWarmup)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            session.TotalVolumeKg = Math.Round(workingSets.Sum(item => item.WeightKg * item.RepsCompleted), 1);
            session.UpdatedAt = nowUtc;

            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);

    /// <summary>Total sessions the user has finished.</summary>
    public async Task<int> GetTotalSessionsCountAsync(
        Guid userId,
        CancellationToken cancellationToken = default) =>
        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken)
                .ConfigureAwait(false);

            var count = await dbContext.WorkoutSessionLogs
                .CountAsync(w => w.UserId == userId && !w.IsDeleted && w.CompletedAt != null, cancellationToken)
                .ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return count;
        }).ConfigureAwait(false);

    /// <summary>The months the user has history for.</summary>
    public async Task<IReadOnlyList<HistoryMonthOptionDto>> GetAvailableHistoryMonthsAsync(
        Guid userId,
        CancellationToken cancellationToken = default) =>
        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken)
                .ConfigureAwait(false);

            var accountZone = await LoadAccountTimeZoneAsync(userId, cancellationToken).ConfigureAwait(false);
            var dates = await dbContext.WorkoutSessionLogs.AsNoTracking()
                .Where(w => w.UserId == userId && !w.IsDeleted && w.CompletedAt != null)
                .Select(w => w.StartedAt)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            return dates
                .Select(date => ToLocalStart(date, accountZone))
                .Select(d => new { d.Year, d.Month })
                .Distinct()
                .OrderByDescending(d => d.Year)
                .ThenByDescending(d => d.Month)
                .Select(d => new HistoryMonthOptionDto(d.Year, d.Month))
                .ToList();
        }).ConfigureAwait(false);

    /// <summary>Sessions finished in a month.</summary>
    public async Task<int> GetWorkoutHistoryCountByMonthAsync(
        Guid userId,
        int year,
        int month,
        CancellationToken cancellationToken = default) =>
        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken)
                .ConfigureAwait(false);

            var accountZone = await LoadAccountTimeZoneAsync(userId, cancellationToken).ConfigureAwait(false);
            var (start, end) = GetHistoryDateRange(year, month, accountZone);
            var count = await dbContext.WorkoutSessionLogs
                .CountAsync(w => w.UserId == userId && !w.IsDeleted && w.CompletedAt != null && w.StartedAt >= start && w.StartedAt < end, cancellationToken)
                .ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return count;
        }).ConfigureAwait(false);

    /// <summary>Builds the summary rows for the given sessions.</summary>
    private static async Task<IReadOnlyList<WorkoutArchiveSummaryDto>> BuildSummariesAsync(
        PostgresDbContext dbContext,
        Guid userId,
        IReadOnlyList<WorkoutSessionLogRecord> sessions,
        TimeZoneInfo accountZone,
        CancellationToken cancellationToken)
    {
        if (sessions.Count == 0)
            return Array.Empty<WorkoutArchiveSummaryDto>();

        var sessionIds = sessions.Select(s => s.Id).ToList();
        var sets = await dbContext.ExerciseSetLogs.AsNoTracking()
            .Where(s => s.UserId == userId && sessionIds.Contains(s.WorkoutSessionLogId) && !s.IsDeleted)
            .OrderBy(s => s.SetNumber)
            .ThenBy(s => s.CreatedAt)
            .Select(s => new { s.WorkoutSessionLogId, s.ExerciseName })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var setsBySession = sets.GroupBy(s => s.WorkoutSessionLogId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var names = await LoadSessionNamesAsync(dbContext, userId, sessions, cancellationToken).ConfigureAwait(false);
        var result = new List<WorkoutArchiveSummaryDto>(sessions.Count);
        foreach (var session in sessions)
        {
            var sessionSets = setsBySession.TryGetValue(session.Id, out var sl) ? sl : [];
            var primaryExercises = sessionSets
                .Select(s => s.ExerciseName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(PrimaryExerciseSummaryCount)
                .ToList();

            var detailKind = sessionSets.Count > 0 ? RecordedSetsDetailKind : NoSetDetailsDetailKind;
            result.Add(new WorkoutArchiveSummaryDto(
                session.Id,
                SessionDisplayNames.Resolve(session.WorkoutName, session.PlannedWorkoutDayId, names),
                DateTime.SpecifyKind(session.StartedAt, DateTimeKind.Utc),
                session.CompletedAt.HasValue ? DateTime.SpecifyKind(session.CompletedAt.Value, DateTimeKind.Utc) : null,
                session.TotalDurationSeconds,
                (double)Math.Round(session.TotalVolumeKg, 1),
                session.Notes,
                session.RpeRating,
                sessionSets.Count,
                primaryExercises,
                detailKind,
                RecordedWallTimePrecision)
            {
                DistanceKm = session.DistanceKm,
                AccountLocalStartedAt = ToLocalStart(session.StartedAt, accountZone)
            });
        }

        return result;
    }

    /// <summary>Derived names for the sessions whose stored name is the planner's placeholder.</summary>
    private static Task<IReadOnlyDictionary<Guid, (string Name, int Exercises)>> LoadSessionNamesAsync(
        PostgresDbContext dbContext, Guid userId, IReadOnlyList<WorkoutSessionLogRecord> sessions,
        CancellationToken cancellationToken) =>
        SessionDisplayNames.LoadAsync(dbContext, userId, sessions
            .Where(session => session.WorkoutName == SessionNameRule.PlaceholderName && session.PlannedWorkoutDayId != null)
            .Select(session => session.PlannedWorkoutDayId!.Value).Distinct().ToArray(), cancellationToken);

    /// <summary>The account's zone, falling back to UTC when none is stored, which every archive date boundary is computed in.</summary>
    private async Task<TimeZoneInfo> LoadAccountTimeZoneAsync(Guid userId, CancellationToken cancellationToken)
    {
        var zoneId = await dbContext.WorkoutAccountPlanningStates.AsNoTracking()
            .Where(state => state.UserId == userId)
            .Select(state => state.TimeZoneId)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(zoneId)) return TimeZoneInfo.Utc;
        try { return TimeZoneInfo.FindSystemTimeZoneById(zoneId); }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            Trace.WriteLine($"PostgresWorkoutArchiveStore: invalid account timezone ({exception.GetType().Name}).");
            return TimeZoneInfo.Utc;
        }
    }

    /// <summary>The local start of a session in the account's zone.</summary>
    private static DateTime ToLocalStart(DateTime startedAt, TimeZoneInfo zone) =>
        DateTime.SpecifyKind(
            TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(startedAt, DateTimeKind.Utc), zone),
            DateTimeKind.Unspecified);

    /// <summary>The UTC bounds of a local date range, which is how the archive query stays indexable.</summary>
    private static (DateTime Start, DateTime End) GetHistoryDateRange(int year, int month, TimeZoneInfo zone)
    {
        if (year is < MinValidYear or > MaxValidYear || month is < MinValidMonth or > MaxValidMonth)
            throw new ArgumentOutOfRangeException(nameof(year), "A valid year and month are required.");
        var start = new DateTime(year, month == 0 ? 1 : month, 1);
        var end = month == 0 ? start.AddYears(1) : start.AddMonths(1);
        return (ToUtcBoundary(start, zone), ToUtcBoundary(end, zone));
    }

    /// <summary>One local boundary as UTC, resolving an ambiguous local time to its first occurrence.</summary>
    private static DateTime ToUtcBoundary(DateTime local, TimeZoneInfo zone)
    {
        // A month can begin in a skipped or repeated hour in some account zones.
        while (zone.IsInvalidTime(local))
            local = local.AddMinutes(1);
        return zone.IsAmbiguousTime(local)
            ? new DateTimeOffset(local, zone.GetAmbiguousTimeOffsets(local).Max()).UtcDateTime
            : TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }
}
