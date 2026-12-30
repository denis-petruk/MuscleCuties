using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Domain.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout;

/// <summary>Reads what <see cref="SessionNameRule" /> needs for days that only carry the planner's placeholder.
/// Read-only; the caller owns the transaction and tenant context.</summary>
internal static class SessionDisplayNames
{
    /// <summary>Shown name and exercise count per day. Days without planned exercises are absent.</summary>
    public static async Task<IReadOnlyDictionary<Guid, (string Name, int Exercises)>> LoadAsync(
        PostgresDbContext dbContext, Guid userId, IReadOnlyCollection<Guid> dayIds, CancellationToken cancellationToken)
    {
        if (dayIds.Count == 0) return new Dictionary<Guid, (string, int)>();
        var rows = await dbContext.WorkoutDayExercises.AsNoTracking()
            .Where(row => row.UserId == userId && dayIds.Contains(row.WorkoutDayId) && !row.IsRemovedByReadiness)
            .Join(dbContext.Exercises, row => row.ExerciseId, exercise => exercise.Id,
                (row, exercise) => new { row.WorkoutDayId, exercise.PrimaryMuscle })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.GroupBy(row => row.WorkoutDayId).ToDictionary(group => group.Key, group =>
            (SessionNameRule.Display(SessionNameRule.PlaceholderName, group.Select(row => row.PrimaryMuscle)),
                group.Count()));
    }

    /// <summary>The stored name, or the derived one when the stored name is the placeholder.</summary>
    public static string Resolve(string storedName, Guid? dayId,
        IReadOnlyDictionary<Guid, (string Name, int Exercises)> days) =>
        dayId is { } id && days.TryGetValue(id, out var day) && storedName == SessionNameRule.PlaceholderName
            ? day.Name
            : SessionNameRule.Display(storedName, []);
}
