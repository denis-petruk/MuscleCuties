using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.Core.Domain.Workout.Planning;

/// <summary>
/// A worsening movement answer changes which exercises the planner may select, not only the automatic dose.
/// The closed mapping keeps the substitution deterministic and keeps free text out of planning. A clinician's
/// advice adds no patterns: the injury itself already leaves out the exercises that load its area.
/// </summary>
public static class InjuryWorseningMovementRule
{
    private static readonly IReadOnlySet<MovementPattern> NoPatterns = new HashSet<MovementPattern>();

    /// <summary>Movement patterns the record says make the injury worse.</summary>
    public static IReadOnlySet<MovementPattern> BlockedPatterns(InjuryWorseningTrigger trigger) => trigger switch
    {
        InjuryWorseningTrigger.OverheadReach => Set(
            MovementPattern.VerticalPush,
            MovementPattern.VerticalPull,
            MovementPattern.LateralRaise),
        InjuryWorseningTrigger.DeepKneeFlexion => Set(
            MovementPattern.SquatPattern,
            MovementPattern.Lunge,
            MovementPattern.KneeFlexion),
        InjuryWorseningTrigger.SpinalLoading => Set(
            MovementPattern.HipHinge,
            MovementPattern.AntiExtension,
            MovementPattern.AntiLateralFlexion),
        InjuryWorseningTrigger.ImpactAndGait => Set(
            MovementPattern.CalfRaise,
            MovementPattern.Lunge),
        InjuryWorseningTrigger.GripAndWristLoad => Set(
            MovementPattern.HorizontalPull,
            MovementPattern.VerticalPull,
            MovementPattern.ElbowFlexion,
            MovementPattern.Climbing),
        _ => NoPatterns
    };

    /// <summary>A set built from the given movement patterns.</summary>
    private static HashSet<MovementPattern> Set(params MovementPattern[] patterns) =>
        patterns.ToHashSet();
}
