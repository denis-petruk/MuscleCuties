
namespace MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;

/// <summary>A fingerprint of the inputs a plan depends on, which is how a cached or stored plan is proven current.</summary>
internal static class PlanningInputFingerprint
{
    /// <summary>The injury part of the fingerprint, ordered by a stable key so the hash does not depend on query order.</summary>
    public static string Injuries(IEnumerable<WorkoutInjuryLogRecord> injuries)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(injuries.OrderBy(item => item.Id).Select(item =>
            new
            {
                item.Id,
                item.SiteFlag,
                item.Status,
                item.Since,
                item.Pain,
                item.Date,
                item.ClearedDate,
                item.WorseningTrigger,
                item.ClinicianAdvisedAvoid
            }).ToArray());
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    /// <summary>
    ///     The training-history part of the fingerprint, over the ids exactly as they are stored. The preview, the saved
    ///     proposal and its acceptance must all use this one: a second formula makes every later preview look stale.
    /// </summary>
    public static string History(IEnumerable<(int ExerciseId, Guid WorkoutLogId, decimal? WeightKg)> logs) =>
        Hash(logs.Select(row => new { row.ExerciseId, row.WorkoutLogId, row.WeightKg }).ToArray());

    /// <summary>Reads the current history and fingerprints it, in the same order the preview reads it.</summary>
    public static async Task<string> LoadHistoryAsync(PostgresDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        var logs = await db.WorkoutExerciseLogs.AsNoTracking()
            .Where(row => row.UserId == userId && row.CompletedSets > 0 && row.CompletedReps > 0)
            .Select(row => new { row.ExerciseId, row.WorkoutLogId, row.WeightKg })
            .OrderBy(row => row.WorkoutLogId).ThenBy(row => row.ExerciseId).ThenBy(row => row.WeightKg)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return History(logs.Select(row => (row.ExerciseId, row.WorkoutLogId, (decimal?)row.WeightKg)));
    }

    /// <summary>SHA-256 hash of the serialized inputs, used to detect changed planning inputs.</summary>
    public static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
}
