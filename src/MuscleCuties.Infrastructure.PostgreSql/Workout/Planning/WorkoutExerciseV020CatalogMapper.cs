using System.Diagnostics;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Infrastructure.PostgreSql.Models.Catalog;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;

/// <summary>Maps a catalog row onto the planner's exercise entry, including the reviewed tag sets.</summary>
public static class WorkoutExerciseV020CatalogMapper
{
    private const decimal SecondsPerMinute = 60m;

    private static readonly InjuryFlag KnownInjuryFlags = Enum.GetValues<InjuryFlag>()
        .Where(flag => flag != InjuryFlag.None)
        .Aggregate(InjuryFlag.None, (current, flag) => current | flag);

    private static readonly EquipmentSet KnownEquipmentFlags = Enum.GetValues<EquipmentSet>()
        .Where(flag => flag != EquipmentSet.None)
        .Aggregate(EquipmentSet.None, (current, flag) => current | flag);

    /// <summary>One catalog row as the planner's entry, carrying only the reviewed values a restriction may use.</summary>
    public static StrengthExerciseCatalogEntry Map(WorkoutExerciseDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var gaps = new List<string>();
        var equipment = MapEquipment(definition.Required, gaps);
        var experiences = ParseEnumSet<ActivityExperience>(definition.SupportedExperiencesV020Json,
            "SupportedExperiences", gaps);
        var demandTags = ParseEnumSet<ActivityDemandTag>(definition.DemandTagsV020Json, "DemandTags", gaps,
            allowEmpty: true);
        var restrictionConflictTags = ParseEnumSet<ActivityDemandTag>(definition.RestrictionConflictTagsV020Json,
            "RestrictionConflictTags", gaps, allowEmpty: true);
        var timingMethods = ParseEnumSet<ExerciseTimingMethod>(definition.SupportedTimingMethodsV020Json,
            "SupportedTimingMethods", gaps);
        var substituteIds = ParseIntegerSet(definition.ReviewedSubstituteExerciseIdsV020Json,
            "ReviewedSubstituteExerciseIds", gaps);
        var catalogVersion = definition.TrainingCatalogVersionV020;
        if (string.IsNullOrWhiteSpace(catalogVersion))
            gaps.Add("TrainingCatalogVersionMissing");
        if (definition.DemandTagsReviewedV020 is not true)
            gaps.Add("DemandTagsNotReviewed");
        if (definition.RestrictionMappingsReviewedV020 is not true)
            gaps.Add("RestrictionMappingsNotReviewed");
        var conditions = ReadReviewConditions(definition.ReviewEvidenceV020Json);
        if (definition.SecondsPerRep == 0 &&
            timingMethods?.Contains(ExerciseTimingMethod.Timed) == true)
            gaps.Add("TimedHoldOrCarryDurationMissing");
        if (!Enum.IsDefined(definition.Pattern))
            gaps.Add("MovementPatternMissingOrInvalid");
        if ((definition.Contraindications & ~KnownInjuryFlags) != InjuryFlag.None)
            gaps.Add("ContraindicationMetadataInvalid");

        var candidate = new ReviewedExerciseCandidate(
            definition.Id,
            catalogVersion ?? string.Empty,
            definition.Pattern,
            equipment,
            experiences,
            demandTags,
            definition.DemandTagsReviewedV020 == true,
            definition.RestrictionMappingsReviewedV020 == true,
            restrictionConflictTags,
            timingMethods,
            definition.SetupSeconds >= 0 ? definition.SetupSeconds / SecondsPerMinute : null,
            substituteIds,
            definition.Contraindications,
            conditions.Experience,
            null,
            conditions.Present,
            conditions.Substitutions,
            definition.UnilateralDoublesTime)
        {
            SkillDemand = definition.SkillDemand,
            FatigueCost = definition.FatigueCost
        };
        return new StrengthExerciseCatalogEntry(definition.Name, candidate,
            Array.AsReadOnly(gaps.Distinct(StringComparer.Ordinal).OrderBy(gap => gap, StringComparer.Ordinal).ToArray()));
    }

    private static (string? Experience, string? General, bool Present,
        IReadOnlyList<DirectedSubstitutionReview>? Substitutions) ReadReviewConditions(
        string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return (null, null, false, null);
        }
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("exercise", out var exercise) ||
                !document.RootElement.TryGetProperty("ownerRestrictionAssessmentAssertion", out _) ||
                !exercise.TryGetProperty("effectiveRestrictionAssessmentStatus", out var assessment) ||
                assessment.GetString() != "OwnerAssessedClearanceSubjectToExistingContraindications" ||
                !exercise.TryGetProperty("experienceConditions", out var experience) ||
                !exercise.TryGetProperty("conditionsAndExclusions", out var general) ||
                !document.RootElement.TryGetProperty("resolvedDirectedSubstitutionReviews", out var substitutions) ||
                string.IsNullOrWhiteSpace(experience.GetString()) ||
                string.IsNullOrWhiteSpace(general.GetString()))
            {
                return (null, null, false, null);
            }
            var directed = new List<DirectedSubstitutionReview>();
            foreach (var pair in substitutions.EnumerateArray())
            {
                if (!pair.TryGetProperty("targetExerciseId", out var target) ||
                    !pair.TryGetProperty("category", out var category) ||
                    !pair.TryGetProperty("conditions", out var pairConditions) ||
                    !Enum.TryParse<DirectedSubstitutionCategory>(category.GetString(), false,
                        out var parsed) || !Enum.IsDefined(parsed) || target.GetInt32() <= 0 ||
                    string.IsNullOrWhiteSpace(pairConditions.GetString()))
                {
                    return (null, null, false, null);
                }
                directed.Add(new DirectedSubstitutionReview(target.GetInt32(), parsed,
                    pairConditions.GetString()!));
            }
            return (experience.GetString(), general.GetString(), true, directed);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
        {
            Trace.WriteLine($"WorkoutExerciseV020CatalogMapper: failed to parse review conditions ({exception.GetType().Name}).");
            return (null, null, false, null);
        }
    }

    /// <summary>The equipment kinds a required set allows.</summary>
    private static IReadOnlySet<ExerciseEquipmentKind>? MapEquipment(EquipmentSet required,
        ICollection<string> gaps)
    {
        var result = new HashSet<ExerciseEquipmentKind>();
        if (required == EquipmentSet.None)
        {
            result.Add(ExerciseEquipmentKind.Bodyweight);
            return result;
        }

        MapFlag(EquipmentSet.Barbell, ExerciseEquipmentKind.Barbell);
        MapFlag(EquipmentSet.Dumbbell, ExerciseEquipmentKind.Dumbbell);
        MapFlag(EquipmentSet.Bands, ExerciseEquipmentKind.ResistanceBand);
        MapFlag(EquipmentSet.Cables, ExerciseEquipmentKind.Cable);
        MapFlag(EquipmentSet.Machines, ExerciseEquipmentKind.Machine);
        MapFlag(EquipmentSet.HipThrustBench, ExerciseEquipmentKind.HipThrustBench);
        MapFlag(EquipmentSet.BackExtension45, ExerciseEquipmentKind.BackExtension45);
        MapFlag(EquipmentSet.PullUpBar, ExerciseEquipmentKind.PullUpBar);
        MapFlag(EquipmentSet.Kettlebell, ExerciseEquipmentKind.Kettlebell);
        MapFlag(EquipmentSet.ClimbingWall, ExerciseEquipmentKind.ClimbingWall);
        MapFlag(EquipmentSet.Sliders, ExerciseEquipmentKind.Sliders);
        MapFlag(EquipmentSet.BandAnchor, ExerciseEquipmentKind.BandAnchor);

        var unknownFlags = required & ~KnownEquipmentFlags;
        if (unknownFlags != EquipmentSet.None)
            gaps.Add($"UnmappedEquipmentFlags:{(int)unknownFlags}");
        return result.Count == 0 ? null : result;

        void MapFlag(EquipmentSet flag, ExerciseEquipmentKind kind)
        {
            if ((required & flag) == flag)
                result.Add(kind);
        }
    }

    /// <summary>The enum tags from their stored JSON, or nothing when the row has never been reviewed.</summary>
    private static IReadOnlySet<TEnum>? ParseEnumSet<TEnum>(string? json, string label, ICollection<string> gaps)
        where TEnum : struct, Enum => ParseEnumSet<TEnum>(json, label, gaps, allowEmpty: false);

    /// <summary>Parses a stored enum set, reporting the values it cannot read.</summary>
    private static IReadOnlySet<TEnum>? ParseEnumSet<TEnum>(string? json, string label, ICollection<string> gaps,
        bool allowEmpty)
        where TEnum : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            gaps.Add($"{label}Missing");
            return null;
        }

        try
        {
            var values = JsonSerializer.Deserialize<string[]>(json);
            if (values is null || (!allowEmpty && values.Length == 0))
            {
                gaps.Add($"{label}Invalid");
                return null;
            }

            var result = new HashSet<TEnum>(values.Length);
            foreach (var value in values)
            {
                if (!Enum.TryParse<TEnum>(value, true, out var parsed) || !Enum.IsDefined(parsed))
                {
                    gaps.Add($"{label}Invalid");
                    return null;
                }
                result.Add(parsed);
            }
            return result;
        }
        catch (JsonException)
        {
            gaps.Add($"{label}Invalid");
            return null;
        }
    }

    /// <summary>The integer ids from their stored JSON, or nothing when the row carries none.</summary>
    private static IReadOnlySet<int>? ParseIntegerSet(string? json, string label, ICollection<string> gaps)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            gaps.Add($"{label}Missing");
            return null;
        }

        try
        {
            var values = JsonSerializer.Deserialize<int[]>(json);
            if (values is null || values.Any(value => value <= 0))
            {
                gaps.Add($"{label}Invalid");
                return null;
            }
            return values.ToHashSet();
        }
        catch (JsonException)
        {
            gaps.Add($"{label}Invalid");
            return null;
        }
    }
}
