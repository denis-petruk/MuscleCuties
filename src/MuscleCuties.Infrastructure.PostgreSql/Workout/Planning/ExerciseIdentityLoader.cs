using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;

/// <summary>Loads the one shared public-to-definition map that every server path uses to prove an exercise identity.</summary>
internal static class ExerciseIdentityLoader
{
    /// <summary>Reads the public catalog and the planner definitions and links them by engine code.</summary>
    internal static async Task<ExerciseIdentityMap> LoadAsync(PostgresDbContext db, CancellationToken ct)
    {
        var publics = await db.Exercises.AsNoTracking()
            .Select(row => new { row.Id, row.Code, row.Name })
            .ToListAsync(ct).ConfigureAwait(false);
        var definitions = await db.WorkoutExerciseDefinitions.AsNoTracking()
            .Select(row => new { row.Id, row.Name, row.SourceExerciseId })
            .ToListAsync(ct).ConfigureAwait(false);
        return ExerciseIdentityMap.Create(
            publics.Select(row => new PublicExerciseIdentity(row.Id, row.Code, row.Name)),
            definitions.Select(row => new ExerciseDefinitionIdentity(row.Id, row.Name, row.SourceExerciseId)));
    }
}
