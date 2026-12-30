using MuscleCuties.UseCases.Features.Cycle.History;

namespace MuscleCuties.Infrastructure.PostgreSql.Cycle.History;

/// <summary>Reads what the phase estimate needs inside a transaction that already carries the tenant setting.</summary>
internal static class PostgresCyclePredictionInputs
{
    /// <summary>The cycles up to the day, the profile's length and the phase logs of the latest cycle.</summary>
    public static async Task<CyclePredictionInputs> LoadAsync(
        PostgresDbContext db, Guid userId, DateOnly today, CancellationToken cancellationToken)
    {
        var cycles = await db.CycleLogs.AsNoTracking()
            .Where(row => row.UserId == userId && row.StartDate <= today)
            .OrderBy(row => row.StartDate)
            .Select(row => new CycleObservation(row.Id, row.StartDate, row.EndDate, row.CycleLength))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var profileCycleLength = await db.UserProfiles.AsNoTracking()
            .Where(row => row.UserId == userId)
            .Select(row => (int?)row.CycleLength)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        // Without a cycle only the quiz phase, which has no cycle link, may stand in for a start.
        var hasCycle = cycles.Count > 0;
        var from = hasCycle ? cycles[^1].StartDate : DateOnly.MinValue;
        var phaseLogs = await db.CyclePhaseLogs.AsNoTracking()
            .Where(row => row.UserId == userId && row.LocalDate >= from && row.LocalDate <= today &&
                          (hasCycle || row.CycleLogId == null))
            .OrderBy(row => row.LocalDate).ThenBy(row => row.Id)
            .Select(row => new CycleManualPhaseLog(row.Phase, row.LocalDate))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new CyclePredictionInputs(cycles, profileCycleLength, phaseLogs);
    }
}
