using MuscleCuties.Core.Domain.Workout;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Infrastructure.PostgreSql.Models.Catalog;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;

/// <summary>
/// One owner for the saved safety facts every planning path reads: which injuries still count,
/// which movement patterns they block, and the parsed equipment and goal answers. Missing or
/// unparseable answers stay missing; nothing here supplies a default.
/// </summary>
internal static class PlanningSafetyInputs
{
    private const string ClearedStatus = "Cleared";

    /// <summary>Today in the account's zone, or nothing when the zone is unknown, so a caller can choose to refuse rather than assume UTC.</summary>
    internal static DateOnly? AccountToday(string? timeZoneId) => AccountToday(timeZoneId, DateTimeOffset.UtcNow);

    /// <summary>The same answer from a caller-supplied instant, which is what a pinned test clock supplies.</summary>
    internal static DateOnly? AccountToday(string? timeZoneId, DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId))
            return null;
        try
        {
            return WorkoutAccountCalendarRule.LocalDate(nowUtc,
                TimeZoneInfo.FindSystemTimeZoneById(timeZoneId));
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return null; }
    }

    /// <summary>
    /// An injury stops counting only when it is cleared on or before the account's known date and
    /// every clearance episode is verified. An unknown date or unverified clearance keeps it active.
    /// The date is also read in the zone the clearance was made in, so moving to an earlier time zone the same day
    /// does not turn a clearance into a future one.
    /// </summary>
    internal static WorkoutInjuryLogRecord[] RelevantInjuries(
        IReadOnlyCollection<WorkoutInjuryLogRecord> injuries,
        IReadOnlyCollection<WorkoutInjuryEpisodeRecord> episodes,
        DateOnly? today, DateTimeOffset nowUtc) =>
        injuries.Where(injury =>
            !string.Equals(injury.Status, ClearedStatus, StringComparison.OrdinalIgnoreCase) || today is null ||
            injury.ClearedDate is null ||
            !episodes.Any(episode => episode.InjuryLogId == injury.Id && !episode.SourceDeleted &&
                episode.ClearedOn == injury.ClearedDate) ||
            episodes.Any(episode => episode.InjuryLogId == injury.Id && (episode.SourceDeleted ||
                episode.ClearedOn is null || string.IsNullOrWhiteSpace(episode.ClearanceTimeZoneId) ||
                episode.ClearanceTimeZoneVersion is null ||
                episode.ClearedOn > today && !(episode.ClearedOn <= AccountToday(episode.ClearanceTimeZoneId, nowUtc)))))
            .ToArray();

    /// <summary>The movement patterns her worsening answers block. The exercises that load an injured area are left out
    /// by <see cref="ActiveInjuryFlags"/>, which every caller applies to the same injuries.</summary>
    internal static HashSet<MovementPattern> BlockedMovementPatterns(IEnumerable<WorkoutInjuryLogRecord> relevantInjuries) =>
        relevantInjuries.SelectMany(injury => InjuryWorseningMovementRule.BlockedPatterns(
            InjuryObservationRule.TryNormalizeWorseningTrigger(injury.WorseningTrigger, out var worsening)
                ? worsening
                : InjuryWorseningTrigger.NotAnswered)).ToHashSet();

    /// <summary>What the ready rules know about each injury. The relevant ones are not cleared; every other one is, and a
    /// later change of the account's time zone never takes that back.</summary>
    internal static ReadyInjuryEvidence[] ClearanceEvidence(IReadOnlyList<WorkoutInjuryLogRecord> injuries,
        IReadOnlyList<WorkoutInjuryLogRecord> relevant, DateOnly? today)
    {
        var restricted = relevant.Select(row => row.Id).ToHashSet();
        return injuries.OrderBy(row => row.Id).Select(row =>
        {
            var cleared = row.ClearedDate is not null && !restricted.Contains(row.Id);
            // The proven clearance day, never later than the account's own today.
            return new ReadyInjuryEvidence((InjuryFlag)row.SiteFlag,
                cleared && row.ClearedDate > today ? today : row.ClearedDate,
                row.ClearedDate is null ? ReadyFieldState.Absent : cleared ? ReadyFieldState.Present : ReadyFieldState.Stale,
                row.ClinicianAdvisedAvoid);
        }).ToArray();
    }

    /// <summary>The injury flags that are still active.</summary>
    internal static InjuryFlag ActiveInjuryFlags(IEnumerable<WorkoutInjuryLogRecord> relevantInjuries) =>
        relevantInjuries.Aggregate(InjuryFlag.None, (flags, injury) => flags | (InjuryFlag)injury.SiteFlag);

    /// <summary>The equipment a stored value names, or nothing.</summary>
    internal static Equipment? ParseEquipment(string? value) =>
        Enum.TryParse<Equipment>(value, true, out var parsed) && Enum.IsDefined(parsed) ? parsed : null;

    /// <summary>True when the current settings rule an exercise out: she excluded it, or it needs equipment she no longer
    /// has. An equipment answer that is missing, and an exercise without reviewed equipment, rule nothing out.</summary>
    internal static bool RuledOutBySettings(int definitionId, IReadOnlySet<ExerciseEquipmentKind>? required,
        IReadOnlySet<int> excluded, IReadOnlySet<ExerciseEquipmentKind>? available) =>
        excluded.Contains(definitionId) ||
        available is not null && required is { Count: > 0 } && !required.IsSubsetOf(available);

    /// <summary>The goal a stored value names, or nothing.</summary>
    internal static UserGoal? ParseGoal(string? value) =>
        Enum.TryParse<UserGoal>(value, true, out var parsed) && Enum.IsDefined(parsed) ? parsed : null;

    /// <summary>The profile's training experience, or nothing when unset.</summary>
    internal static TrainingExperienceLevel? ProfileTrainingExperience(
        WorkoutAccountPlanningStateRecord? planningState, UserProfileRecord? profile) =>
        planningState?.EffectiveExperience ?? (Enum.TryParse<TrainingExperienceLevel>(
            profile?.TrainingExperienceLevel, true, out var level) && Enum.IsDefined(level) ? level : null);

}
