using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UseCases.Features.Workout.Planning;

namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>What a plan preview says about itself: a few short notes in order of importance, and the rest for the details.</summary>
public sealed record StrengthPlanNotes(IReadOnlyList<string> Shown, IReadOnlyList<string> Details)
{
    /// <summary>The most notes shown at once. Safety limits and a smaller volume come first and are shown even beyond it.</summary>
    public const int MaximumShown = 3;

    private const string Unnamed = "";

    // Said by the muscle sentences or by the volume note, so their own text would only repeat it.
    private static readonly HashSet<string> SaidByVolumeNote = new(StringComparer.Ordinal)
    {
        "StrengthVolumeReducedToFitDurationOrSchedule", "PartialCoverageDueToSessionDuration", "MovementOmittedForDuration",
        "SingleStrengthSessionForRecoverySpacing"
    };

    private static readonly HashSet<string> SaidByMuscleNotes = new(StringComparer.Ordinal)
    {
        "OneDayFullBodyHasLimitedWeeklyCoverage", "StrengthDaysInsufficientForMinimumCoverage",
        "PrimaryRegionCoverageBelowMinimum", "LowerBodyCoverageBelowMinimum", "WeeklyDirectVolumeBelowTarget",
        "PrimaryRegionCoverageBelowPreferred", "ThreeExposuresUnavailableWithTwoStrengthDays",
        "WeeklyCoverageMissing_DirectCalves", "WeeklyCoverageMissing_DirectRearDelts",
        "WeeklyCoverageBelowTarget_DynamicCore", "WeeklyCoverageBelowTarget_DirectGluteDays"
    };

    private static readonly HashSet<string> DaysReduced = new(StringComparer.Ordinal)
    {
        "StrengthDaysReduced", "StrengthSessionsExceedAvailableWeekdays"
    };

    /// <summary>The notes of a preview.</summary>
    /// <param name="preview">The plan being shown.</param>
    /// <param name="scheduleReasons">What the schedule says about her answers, already as text.</param>
    /// <param name="sessionMinutes">The workout length she saved, when it is known.</param>
    public static StrengthPlanNotes From(StrengthPlanPreviewResponseV020? preview,
        IEnumerable<string>? scheduleReasons = null, int? sessionMinutes = null)
    {
        if (preview is null)
            return new([], []);

        var codes = preview.LimitationCodes.Concat(preview.AdvisoryCodes)
            .Concat(preview.GenerationV2?.MissingGaps ?? [])
            .Distinct(StringComparer.Ordinal).ToArray();
        // The reason that blocks the plan stands beside the disabled button; it is not said again here.
        var blocking = preview.Status == "Feasible" ? string.Empty
            : StrengthPlanGenerationDisplayMapper.GetPreviewLimitationMessage(preview);
        var muscles = MuscleNotes(preview, codes);

        var safety = codes.Where(StrengthPlanReasonTexts.IsSafety)
            .Select(code => StrengthPlanReasonTexts.Family(code) == "SessionWithheld"
                ? StrengthPlanGenerationDisplayMapper.SessionWithheldNote(preview)
                : StrengthPlanGenerationDisplayMapper.ScheduleReasonMessage(code))
            .Append(StrengthPlanGenerationDisplayMapper.SessionWithheldNote(preview));
        var others = codes.Where(code => !StrengthPlanReasonTexts.IsSafety(code) &&
                !StrengthPlanGenerationDisplayMapper.IsInformationalDiagnosticCode(code) &&
                !SaidByVolumeNote.Contains(StrengthPlanReasonTexts.Family(code)) &&
                (muscles.Count == 0 || !SaidByMuscleNotes.Contains(StrengthPlanReasonTexts.Family(code))))
            .ToArray();
        var main = (scheduleReasons ?? [])
            .Concat(preview.GenerationV2?.ReadinessAdaptationApplied == true
                ? [UiTextCatalog.Get("Workout_Generation_CoachExplanation")] : [])
            .Concat(muscles)
            // The goal is what she chose herself, so it comes last.
            .Concat(others.OrderBy(code => code.StartsWith("Goal", StringComparison.Ordinal))
                .Select(StrengthPlanGenerationDisplayMapper.ScheduleReasonMessage));

        // Applying the plan also accepts its smaller volume, so that note never moves to the details either.
        var first = Said(safety.Concat(VolumeNotes(preview, codes, sessionMinutes)), blocking);
        var rest = Said(main, blocking).Except(first, StringComparer.Ordinal).ToArray();
        var room = Math.Max(0, MaximumShown - first.Length);
        return new([.. first, .. rest.Take(room)], [.. rest.Skip(room)]);
    }

    private static string[] Said(IEnumerable<string> notes, string blocking) =>
        notes.Where(note => !string.IsNullOrWhiteSpace(note) && note != blocking).Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>Why the plan is smaller than a full one, as exactly as the plan itself proves it.</summary>
    private static IEnumerable<string> VolumeNotes(StrengthPlanPreviewResponseV020 preview, string[] codes, int? sessionMinutes)
    {
        if (StrengthPlanGenerationDisplayMapper.RecoverySpacingFallbackNotice(preview) is { } spacing)
        {
            yield return spacing;
            yield break;
        }
        if (codes.Any(code => StrengthPlanReasonTexts.Family(code) is "PartialCoverageDueToSessionDuration" or "MovementOmittedForDuration"))
        {
            yield return LengthNote(preview, sessionMinutes);
            yield break;
        }
        if (preview.RequiresReducedVolumeAcknowledgment() && !codes.Any(DaysReduced.Contains))
            yield return UiTextCatalog.Get("Workout_Generation_ReducedVolumeNotice");
    }

    private static string LengthNote(StrengthPlanPreviewResponseV020 preview, int? sessionMinutes)
    {
        // A length the sessions do not keep to is not the one the plan was cut to.
        if (sessionMinutes is not { } minutes || preview.Sessions.Count == 0 ||
            preview.Sessions.Any(session => session.EstimatedMinutes > minutes))
            return UiTextCatalog.Get("Workout_Generation_VolumeFitsLength");
        return preview.Sessions is [{ PlannedWeekday: { } day }]
            ? UiTextCatalog.Format("Workout_Generation_VolumeFitsMinutesOnDayFormat", minutes,
                OnDay(day))
            : UiTextCatalog.Format("Workout_Generation_VolumeFitsMinutesFormat", minutes);
    }

    private static string OnDay(DayOfWeek day) => UiTextCatalog.Get(day switch
    {
        DayOfWeek.Monday => "Workout_Generation_OnMonday",
        DayOfWeek.Tuesday => "Workout_Generation_OnTuesday",
        DayOfWeek.Wednesday => "Workout_Generation_OnWednesday",
        DayOfWeek.Thursday => "Workout_Generation_OnThursday",
        DayOfWeek.Friday => "Workout_Generation_OnFriday",
        DayOfWeek.Saturday => "Workout_Generation_OnSaturday",
        _ => "Workout_Generation_OnSunday"
    });

    /// <summary>The muscles in one sentence per finding: trained once, not trained directly, less than the target.</summary>
    private static List<string> MuscleNotes(StrengthPlanPreviewResponseV020 preview, string[] codes)
    {
        var notes = new List<string>();
        var regions = (preview.WeeklyCoverage?.Regions ?? []).Where(region => region?.GapReason is not null).ToArray();
        if (regions.Length == 0)
        {
            Add("Workout_Generation_MusclesBelowTargetFormat", codes
                .Where(code => StrengthPlanReasonTexts.Family(code) is
                    "PrimaryRegionCoverageBelowMinimum" or "LowerBodyCoverageBelowMinimum")
                .Select(code => code[(code.LastIndexOf('_') + 1)..]));
            return notes;
        }

        // Work the catalogue has not credited yet is not "no work", so those muscles are left out of the sentences.
        var counted = regions.Where(region => region.GapReason != "MissingReviewedAttribution").ToArray();
        var single = preview.Sessions.Count == 1;
        var once = counted.Where(region => region.DirectSets > 0 && region.GapReason == "FewerThanTwoDeliveredOccurrences" &&
            (single || region.MeaningfulOccurrences == 1)).ToArray();
        var none = counted.Where(region => region.DirectSets == 0).ToArray();
        Add("Workout_Generation_MusclesOnceFormat", once.Select(region => region.Region));
        Add("Workout_Generation_MusclesNotDirectFormat", none.Select(region => region.Region));
        Add("Workout_Generation_MusclesBelowTargetFormat", counted.Except(once).Except(none).Select(region => region.Region));
        if (counted.Length < regions.Length)
            notes.Add(StrengthPlanGenerationDisplayMapper.ScheduleReasonMessage("MissingReviewedAttribution"));
        return notes;

        void Add(string key, IEnumerable<string> muscles)
        {
            var names = muscles.Select(MuscleName).Where(name => name != Unnamed).Distinct(StringComparer.Ordinal).ToArray();
            if (names.Length > 0)
                notes.Add(UiTextCatalog.Format(key, string.Join(", ", names)));
        }
    }

    /// <summary>The muscle as it stands inside a sentence; nothing for a name this version does not know.</summary>
    private static string MuscleName(string region)
    {
        var key = region switch
        {
            "Chest" => "Workout_Generation_MuscleInline_Chest",
            "LatsUpperBack" or "Back" => "Workout_Generation_MuscleInline_LatsUpperBack",
            "Deltoids" => "Workout_Generation_MuscleInline_Deltoids",
            "LateralDelts" => "Workout_Generation_MuscleInline_LateralDelts",
            "RearDelts" => "Workout_Generation_MuscleInline_RearDelts",
            "AnteriorDelts" => "Workout_Generation_MuscleInline_AnteriorDelts",
            "Quadriceps" => "Workout_Generation_MuscleInline_Quadriceps",
            "Hamstrings" => "Workout_Generation_MuscleInline_Hamstrings",
            "Glutes" or "GluteusMaximus" => "Workout_Generation_MuscleInline_Glutes",
            "Biceps" => "Workout_Generation_MuscleInline_Biceps",
            "Triceps" => "Workout_Generation_MuscleInline_Triceps",
            "Calves" => "Workout_Generation_MuscleInline_Calves",
            "Trunk" or "Core" => "Workout_Generation_MuscleInline_Trunk",
            "Abductors" or "HipAbductors" => "Workout_Generation_MuscleInline_Abductors",
            "Adductors" or "HipAdductors" => "Workout_Generation_MuscleInline_Adductors",
            _ => null
        };
        return key is null ? Unnamed : UiTextCatalog.Get(key);
    }
}
