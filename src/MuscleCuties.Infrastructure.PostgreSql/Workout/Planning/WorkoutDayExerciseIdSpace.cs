using MuscleCuties.Core.Domain.Workout.Planning;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;

/// <summary>
///     Which id space a stored exercise id is in. Rows of the V2 planner store definition ids. Older rows store public
///     catalog ids. The space follows the row's planning template and slot, so it can be decided from any identity that
///     carries those two fields, such as a day row, an omitted slot or a restoration slot.
/// </summary>
internal static class WorkoutDayExerciseIdSpace
{
    /// <summary>True when the stored id is a definition id. Otherwise it is a public catalog id.</summary>
    internal static bool UsesDefinitionId(string? planningTemplateId, string? planningSlotId) =>
        planningTemplateId == "MC-V2" || planningSlotId?.StartsWith("v2-", StringComparison.Ordinal) == true;

    /// <summary>
    ///     The definition id of a stored id in its own space. Null when a public id has no proven definition, so the
    ///     caller must drop the evidence rather than credit a neighbour.
    /// </summary>
    internal static int? DefinitionIdOf(ExerciseIdentityMap identity, string? planningTemplateId, string? planningSlotId,
        int storedId) =>
        UsesDefinitionId(planningTemplateId, planningSlotId) ? storedId : identity.DefinitionIdForPublic(storedId);
}
