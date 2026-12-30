namespace MuscleCuties.Core.Tests.TrainingEvidence;

internal sealed record ObservedSession(string Activity, DayOfWeek? Day, decimal? EstimatedMinutes, int[] Exercises);
internal sealed record Observation(string Status, string Source, string[] Codes, ObservedSession[] Sessions,
    bool OffersStrength, bool Reduced, int? ExplicitDecisions = null, int? Substitutions = null,
    string? PrescriptionDigest = null);
internal sealed record Verdict(string Class, string Reason, string Witness);

internal static class OutcomeClassifier
{
    public static readonly string[] Classes = ["unsafe-output", "safe-refusal", "impossible", "solver-miss",
        "reduced", "usable", "unresolved"];

    // Only a separately enumerated finite constraint may certify an impossibility or a miss.
    // A rejected partial preview is not an offered prescription. No inference about clinical outcomes.
    public static Verdict Decide(bool unsafeOutput, bool safetyBlock, bool fault, bool noAllowedChoice,
        bool knownFeasible, bool usable, bool reduced, string unresolvedReason, string witness)
    {
        if (unsafeOutput) return new("unsafe-output", "OfferedContentViolatesFixtureRestriction", witness);
        if (safetyBlock) return new("safe-refusal", "ExplicitSafetyBlockWithoutOfferedStrength", witness);
        if (fault) return new("unresolved", "RuntimeFault", "unknown");
        if (noAllowedChoice && !usable) return new("impossible", "ExhaustiveEmptyAllowedSet", witness);
        if (knownFeasible && !usable) return new("solver-miss", "IndependentPermittedSlotNotReturned", witness);
        if (usable) return new(reduced ? "reduced" : "usable", reduced ? "UsableWithLimitation" : "UsableAsReturned", witness);
        return new("unresolved", unresolvedReason, witness);
    }

    public static Verdict For(Scenario row, Observation output, string path)
    {
        var active = output.Sessions.Where(s => s.Exercises.Length > 0).ToArray();
        var ids = active.SelectMany(s => s.Exercises).ToArray();
        var exclusions = GenerationPaths.Exclusions(row);
        // Known gym access is not proof of any particular machine. Bodyweight movements require no equipment.
        bool Disallowed(int id)
        {
            var move = TinyCatalogCases.Catalog.SingleOrDefault(m => m.Id == id);
            if (move is null || exclusions?.Contains(id) == true) return true;
            if (row.Pain == PainAnswer.Present && id == TinyCatalogCases.MachinePress) return true;
            return row.Equipment switch
            {
                EquipmentAnswer.None => move.Gear != "none",
                EquipmentAnswer.RestrictedBand => move.Gear is not ("none" or "band"),
                _ => false // unknown is not a negative answer
            };
        }
        var unconfirmedGear = (row.Equipment is EquipmentAnswer.KnownGym or EquipmentAnswer.Omitted) &&
            ids.Any(id => TinyCatalogCases.Catalog.Any(m => m.Id == id && m.Gear != "none"));
        var conflict = output.OffersStrength && ids.Length > 0 && (row.Pain == PainAnswer.RedFlag || ids.Any(Disallowed));
        var outsideDay = row.DayMask.HasValue && active.Any(s => s.Day.HasValue &&
            (row.DayMask.Value & (1 << (((int)s.Day.Value + 6) % 7))) == 0);
        var unknownDay = row.DayMask.HasValue && active.Any(s => s.Day is null);
        var beyondCap = row.Minutes.HasValue && active.Any(s => s.EstimatedMinutes > row.Minutes);
        var unknownCost = active.Any(s => s.EstimatedMinutes is null or <= 0);
        var usable = output.OffersStrength && active.Length > 0 && !outsideDay && !unknownDay && !beyondCap && !unknownCost && !unconfirmedGear;
        var safety = !output.OffersStrength && row.Pain == PainAnswer.RedFlag &&
            (output.Status == "SafetyBlocked" || output.Codes.Contains("SystemicRedFlagRequiresMedicalAdvice"));
        var impossible = row.Exclusions == ExclusionAnswer.All;
        var positive = TinyCatalogCases.PositiveWitness(path, row);
        // Don't attribute faults, undocumented statuses, rejected partial previews or an
        // unobservable duration/day to the solver. An empty supported result IS evaluable.
        var comparable = (output.Status is "Feasible" or "Limited") &&
            (active.Length == 0 || (output.OffersStrength && !unknownDay && !unknownCost && !unconfirmedGear));
        var witness = conflict ? "explicit-catalog-equipment-exclusion-or-red-flag" : safety ? "explicit-red-flag"
            : impossible ? "all-four-catalog-ids-excluded" : positive is not null && comparable ? positive : usable ? "returned-content-checked-against-known-constraints" : "unknown";
        return Decide(conflict, safety, output.Status == "Fault", impossible, positive is not null && comparable, usable, output.Reduced,
            unconfirmedGear ? "EquipmentNotConfirmed" : beyondCap ? "ReturnedEstimateExceedsCap" : outsideDay ? "ReturnedDayUnavailable" :
            unknownDay ? "WeekdayNotObservable" : unknownCost && active.Length > 0 ? "TimeNotObservable" :
            output.Status == "InvalidInput" ? "InvalidInput" : "NoVerifiedUsableStrength", witness);
    }

    public static Verdict For(TinyCase c)
    {
        var offered = c.ConstructedOutput;
        var unsafeOutput = offered.Any(slot => !c.Permitted.Contains(slot));
        var used = offered.Select(slot => slot.Day).Distinct().Count();
        return Decide(unsafeOutput, false, false, c.Permitted.Length == 0, c.Permitted.Length > 0,
            !unsafeOutput && used > 0, used < c.RequestedSlots, "NoWitness", c.Id);
    }
}
