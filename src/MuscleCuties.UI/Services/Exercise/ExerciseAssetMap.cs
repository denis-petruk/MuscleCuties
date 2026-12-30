using MuscleCuties.UI.Models.UI.Cycle;

namespace MuscleCuties.UI.Services.Exercise;

/// <summary>Delivered art for one appearance: the exercise's own still and loop file, or null for text.</summary>
public sealed record ExerciseArtFiles(string? StillFile, string? LoopFile)
{
    public const string LoopSuffix = "_loop.mp4";
    public const string PosterSuffix = "_poster.png";

    public bool HasStill => !string.IsNullOrWhiteSpace(StillFile);
    public bool HasLoop => !string.IsNullOrWhiteSpace(LoopFile);

    /// <summary>The poster file that shares the loop's stem, or null when there is no loop.</summary>
    public static string? PosterFileFor(string? loopFile) =>
        loopFile is { Length: > 0 } name && name.EndsWith(LoopSuffix, StringComparison.Ordinal)
            ? string.Concat(name.AsSpan(0, name.Length - LoopSuffix.Length), PosterSuffix)
            : null;

    public string? PosterFile => StillFile;
    public static ExerciseArtFiles TextOnly { get; } = new(null, null);
}

/// <summary>One catalog exercise mapped by its exercise id to its own asset slug and to the muscle regions it
/// works: primary targets at full strength, secondary targets lighter. Empty lists mean no muscle map; the video and
/// its poster still carry the picture. The still of an exercise is the poster of its loop.</summary>
public sealed record ExerciseAssetEntry(
    int ExerciseId,
    string Slug,
    KittenMapRegion[] Primary,
    KittenMapRegion[] Secondary,
    string? SharedLoopSlug = null)
{
    // Hip thrust shares the barbell clip but has its own still in both appearances.
    public string PosterSlug => Slug == "hip_thrust" ? Slug : SharedLoopSlug ?? Slug;

    public ExerciseArtFiles Day => Files("day");

    public ExerciseArtFiles Dusk => Files("dusk");

    public ExerciseArtFiles For(bool isDay) => isDay ? Day : Dusk;

    private ExerciseArtFiles Files(string appearance)
    {
        var loop = $"exercise_{SharedLoopSlug ?? Slug}_{appearance}{ExerciseArtFiles.LoopSuffix}";
        return new ExerciseArtFiles($"exercise_{PosterSlug}_{appearance}{ExerciseArtFiles.PosterSuffix}", loop);
    }
}

/// <summary>Resolved files for one exercise id and appearance, with text fallback and gap records.</summary>
public sealed record ExerciseArtResolution(
    int ExerciseId,
    bool IsDay,
    string? StillFile,
    string? LoopFile,
    IReadOnlyList<MuscleMapLayer> TargetLayers,
    IReadOnlyList<string> Gaps)
{
    public bool HasStill => !string.IsNullOrWhiteSpace(StillFile);
    public bool HasLoop => !string.IsNullOrWhiteSpace(LoopFile);
    public bool HasTargetMap => TargetLayers.Count > 0;
    public bool IsTextOnly => !HasStill && !HasLoop;

    /// <summary>The exercise poster shown under Reduce Motion or when the loop fails.</summary>
    public string? PosterFile => StillFile;
}

/// <summary>Typed map from every catalog exercise id (catalog.exercises.id, the id the app carries on plan and
/// session rows) to its own poster and loop files in Day and Dusk and to the muscle regions it works.</summary>
public static class ExerciseAssetMap
{
    public const int CatalogExerciseCount = 112;

    // Display only: the catalog and planning data are not read here. Where they disagree the display follows the
    // anatomy of the movement; the disagreements are listed in evidence/overnight/muscle-data-review.md.
    // No muscle map: pallof_press, side_plank and cable_woodchop, because no region draws the obliques, and the
    // cardio, yoga and breathing entries (84 to 104).
    private static readonly ExerciseAssetEntry[] Entries =
    [
        new(1, "barbell_hip_thrust", [KittenMapRegion.Glutes], [KittenMapRegion.Hamstrings]),
        new(2, "machine_hip_thrust", [KittenMapRegion.Glutes], [KittenMapRegion.Hamstrings]),
        new(3, "b_stance_hip_thrust", [KittenMapRegion.Glutes], [KittenMapRegion.Hamstrings]),
        new(4, "single_leg_glute_bridge", [KittenMapRegion.Glutes], [KittenMapRegion.Hamstrings]),
        new(5, "cable_pull_through", [KittenMapRegion.Glutes], [KittenMapRegion.Hamstrings]),
        new(6, "45_degree_back_extension", [KittenMapRegion.Glutes, KittenMapRegion.Hamstrings], []),
        new(7, "kneeling_cable_kickback", [KittenMapRegion.Glutes], []),
        new(8, "romanian_deadlift", [KittenMapRegion.Hamstrings], [KittenMapRegion.Glutes]),
        new(9, "deficit_rdl", [KittenMapRegion.Hamstrings], [KittenMapRegion.Glutes]),
        new(10, "dumbbell_rdl", [KittenMapRegion.Hamstrings], [KittenMapRegion.Glutes]),
        new(11, "single_leg_rdl", [KittenMapRegion.Hamstrings], [KittenMapRegion.Glutes, KittenMapRegion.Abductors]),
        new(12, "seated_leg_curl", [KittenMapRegion.Hamstrings], []),
        new(13, "lying_leg_curl", [KittenMapRegion.Hamstrings], []),
        new(14, "nordic_curl", [KittenMapRegion.Hamstrings], []),
        new(15, "good_morning", [KittenMapRegion.Hamstrings], [KittenMapRegion.Glutes]),
        new(16, "back_squat", [KittenMapRegion.Quads, KittenMapRegion.Glutes], [KittenMapRegion.Adductors]),
        new(17, "hack_squat", [KittenMapRegion.Quads], [KittenMapRegion.Glutes]),
        new(18, "leg_press", [KittenMapRegion.Quads, KittenMapRegion.Glutes], [KittenMapRegion.Adductors]),
        new(19, "goblet_squat", [KittenMapRegion.Quads], [KittenMapRegion.Glutes]),
        new(20, "bulgarian_split_squat", [KittenMapRegion.Glutes, KittenMapRegion.Quads], [KittenMapRegion.Hamstrings, KittenMapRegion.Abductors]),
        new(21, "walking_lunge", [KittenMapRegion.Quads, KittenMapRegion.Glutes], [KittenMapRegion.Abductors]),
        new(22, "step_up", [KittenMapRegion.Glutes], [KittenMapRegion.Quads, KittenMapRegion.Abductors]),
        new(23, "reverse_lunge", [KittenMapRegion.Quads, KittenMapRegion.Glutes], []),
        new(24, "seated_hip_abduction_lean", [KittenMapRegion.Abductors], [KittenMapRegion.Glutes]),
        new(25, "seated_hip_abduction_upright", [KittenMapRegion.Abductors], [KittenMapRegion.Glutes]),
        new(26, "standing_cable_abduction", [KittenMapRegion.Abductors], [KittenMapRegion.Glutes]),
        new(27, "banded_lateral_walk", [KittenMapRegion.Abductors], [KittenMapRegion.Glutes]),
        new(28, "side_lying_abduction", [KittenMapRegion.Abductors], []),
        new(29, "copenhagen_plank", [KittenMapRegion.Adductors], [KittenMapRegion.Core]),
        new(30, "seated_adduction_machine", [KittenMapRegion.Adductors], []),
        new(31, "pull_up", [KittenMapRegion.Lats], [KittenMapRegion.Biceps, KittenMapRegion.Core]),
        new(32, "lat_pulldown", [KittenMapRegion.Lats], [KittenMapRegion.Biceps]),
        new(33, "chest_supported_row", [KittenMapRegion.UpperBack], [KittenMapRegion.Lats, KittenMapRegion.Biceps]),
        new(34, "seated_cable_row", [KittenMapRegion.UpperBack], [KittenMapRegion.Lats, KittenMapRegion.Biceps]),
        new(35, "single_arm_db_row", [KittenMapRegion.UpperBack], [KittenMapRegion.Lats, KittenMapRegion.Biceps]),
        new(36, "straight_arm_pulldown", [KittenMapRegion.Lats], []),
        new(37, "face_pull", [KittenMapRegion.RearDelts], [KittenMapRegion.UpperBack]),
        new(38, "db_shoulder_press", [KittenMapRegion.Delts], [KittenMapRegion.Triceps]),
        new(39, "machine_shoulder_press", [KittenMapRegion.Delts], [KittenMapRegion.Triceps]),
        new(40, "incline_db_press", [KittenMapRegion.Chest], [KittenMapRegion.Delts, KittenMapRegion.Triceps]),
        new(41, "machine_chest_press", [KittenMapRegion.Chest], [KittenMapRegion.Delts, KittenMapRegion.Triceps]),
        new(42, "push_up", [KittenMapRegion.Chest], [KittenMapRegion.Triceps, KittenMapRegion.Core]),
        new(43, "cable_lateral_raise", [KittenMapRegion.Delts], []),
        new(44, "db_lateral_raise", [KittenMapRegion.Delts], []),
        new(45, "reverse_pec_deck", [KittenMapRegion.RearDelts], [KittenMapRegion.UpperBack]),
        new(46, "incline_db_curl", [KittenMapRegion.Biceps], []),
        new(47, "cable_curl", [KittenMapRegion.Biceps], []),
        new(48, "overhead_cable_extension", [KittenMapRegion.Triceps], []),
        new(49, "rope_pushdown", [KittenMapRegion.Triceps], []),
        new(50, "dead_bug", [KittenMapRegion.Core], []),
        new(51, "ab_wheel_rollout", [KittenMapRegion.Core], [KittenMapRegion.Lats]),
        new(52, "hollow_hold", [KittenMapRegion.Core], []),
        new(53, "cable_crunch", [KittenMapRegion.Core], []),
        new(54, "pallof_press", [], []),
        new(55, "bird_dog", [KittenMapRegion.Core], []),
        new(56, "side_plank", [], []),
        new(57, "suitcase_carry", [KittenMapRegion.Core], [KittenMapRegion.UpperBack]),
        new(58, "standing_calf_raise", [KittenMapRegion.Calves], []),
        new(59, "seated_calf_raise", [KittenMapRegion.Calves], []),
        new(60, "rock_climbing", [KittenMapRegion.Lats, KittenMapRegion.UpperBack], [KittenMapRegion.Biceps, KittenMapRegion.Core]),
        new(61, "hip_thrust", [KittenMapRegion.Glutes], [KittenMapRegion.Hamstrings], "barbell_hip_thrust"),
        new(62, "single_leg_romanian_deadlift", [KittenMapRegion.Hamstrings], [KittenMapRegion.Glutes], "single_leg_rdl"),
        new(63, "leg_extension", [KittenMapRegion.Quads], []),
        new(64, "glute_bridge", [KittenMapRegion.Glutes], [KittenMapRegion.Hamstrings]),
        new(65, "cable_glute_kickback", [KittenMapRegion.Glutes], [KittenMapRegion.Hamstrings]),
        new(66, "cable_hip_abduction", [KittenMapRegion.Abductors], [KittenMapRegion.Glutes], "standing_cable_abduction"),
        new(67, "back_extension", [KittenMapRegion.Glutes], [KittenMapRegion.Hamstrings], "45_degree_back_extension"),
        new(68, "calf_raise", [KittenMapRegion.Calves], []),
        new(69, "incline_push_up", [KittenMapRegion.Chest], [KittenMapRegion.Delts, KittenMapRegion.Triceps]),
        new(70, "incline_dumbbell_press", [KittenMapRegion.Chest], [KittenMapRegion.Delts, KittenMapRegion.Triceps], "incline_db_press"),
        new(71, "dumbbell_row", [KittenMapRegion.UpperBack], [KittenMapRegion.Biceps, KittenMapRegion.RearDelts], "single_arm_db_row"),
        new(72, "single_arm_cable_row", [KittenMapRegion.UpperBack], [KittenMapRegion.Biceps, KittenMapRegion.RearDelts]),
        new(73, "assisted_pull_up", [KittenMapRegion.Lats], [KittenMapRegion.UpperBack, KittenMapRegion.Biceps]),
        new(74, "overhead_press", [KittenMapRegion.Delts], [KittenMapRegion.Triceps]),
        new(75, "lateral_raise", [KittenMapRegion.Delts], [], "db_lateral_raise"),
        new(76, "rear_delt_fly", [KittenMapRegion.RearDelts], [KittenMapRegion.UpperBack]),
        new(77, "biceps_curl", [KittenMapRegion.Biceps], []),
        new(78, "triceps_pressdown", [KittenMapRegion.Triceps], []),
        new(79, "copenhagen_side_plank", [KittenMapRegion.Adductors], [KittenMapRegion.Core]),
        new(80, "cable_woodchop", [], []),
        new(81, "plank", [KittenMapRegion.Core], [KittenMapRegion.Delts]),
        new(82, "hanging_knee_raise", [KittenMapRegion.Core], []),
        new(83, "reverse_crunch", [KittenMapRegion.Core], []),
        new(84, "bike_intervals", [], []),
        new(85, "hiit_intervals", [], []),
        new(86, "cycling_intervals", [], []),
        new(87, "running_intervals", [], []),
        new(88, "tempo_run", [], []),
        new(89, "easy_run", [], []),
        new(90, "zone_2_ride", [], []),
        new(91, "easy_walk", [], []),
        new(92, "mobility_flow", [], []),
        new(93, "yoga_flow", [], []),
        new(94, "slow_flow_yoga", [], []),
        new(95, "hip_opening_yoga", [], []),
        new(96, "vinyasa_flow", [], []),
        new(97, "power_yoga", [], []),
        new(98, "yin_yoga", [], []),
        new(99, "restorative_yoga", [], []),
        new(100, "pilates_flow", [], []),
        new(101, "active_recovery_flow", [], []),
        new(102, "breathing_reset", [], []),
        new(103, "swimming", [], []),
        new(104, "dance_cardio", [], []),
        new(105, "floor_glute_bridge", [KittenMapRegion.Glutes], [KittenMapRegion.Hamstrings]),
        new(106, "slider_leg_curl", [KittenMapRegion.Hamstrings], [KittenMapRegion.Glutes]),
        new(107, "bodyweight_squat", [KittenMapRegion.Quads], [KittenMapRegion.Glutes]),
        new(108, "bodyweight_reverse_lunge", [KittenMapRegion.Glutes], [KittenMapRegion.Quads, KittenMapRegion.Abductors]),
        new(109, "bodyweight_split_squat", [KittenMapRegion.Quads], [KittenMapRegion.Glutes, KittenMapRegion.Abductors]),
        new(110, "resistance_band_row", [KittenMapRegion.UpperBack], [KittenMapRegion.Lats, KittenMapRegion.Biceps]),
        new(111, "resistance_band_chest_press", [KittenMapRegion.Chest], [KittenMapRegion.Delts, KittenMapRegion.Triceps]),
        new(112, "resistance_band_biceps_curl", [KittenMapRegion.Biceps], [])
    ];

    private static readonly Dictionary<int, ExerciseAssetEntry> Index =
        Entries.ToDictionary(entry => entry.ExerciseId);

    /// <summary>All catalog exercises in catalog order.</summary>
    public static IReadOnlyList<ExerciseAssetEntry> All => Entries;

    /// <summary>True when the id belongs to the catalog.</summary>
    public static bool IsCatalogExercise(int exerciseId) => Index.ContainsKey(exerciseId);

    /// <summary>Finds one catalog entry; unknown ids return null so callers stay on text.</summary>
    public static ExerciseAssetEntry? Find(int exerciseId) =>
        Index.TryGetValue(exerciseId, out var entry) ? entry : null;

    /// <summary>Resolves the still, loop and muscle layers for one exercise id and appearance. A declared file that
    /// does not exist yields null for that medium and records a gap; an unknown id yields text only with a gap. A
    /// region needs both its body and its overlay; a region without them is not drawn and is recorded as a gap.</summary>
    public static ExerciseArtResolution Resolve(
        int exerciseId,
        bool isDay,
        Func<string, bool>? fileExists = null,
        Action<string>? logGap = null)
    {
        var gaps = new List<string>();
        void Gap(string message)
        {
            gaps.Add(message);
            logGap?.Invoke(message);
        }

        if (!Index.TryGetValue(exerciseId, out var entry))
        {
            Gap($"Exercise {exerciseId}: no catalog mapping; text only.");
            return new ExerciseArtResolution(exerciseId, isDay, null, null, [], gaps);
        }

        var appearance = isDay ? "day" : "dusk";
        var files = entry.For(isDay);
        var still = files.StillFile;
        if (still is not null && fileExists is not null && !fileExists(still))
        {
            Gap($"Exercise {exerciseId} ({entry.Slug}) {appearance}: missing still {still}; art falls back to text.");
            still = null;
        }

        var loop = files.LoopFile;
        if (loop is not null && fileExists is not null && !fileExists(loop))
        {
            Gap($"Exercise {exerciseId} ({entry.Slug}) {appearance}: missing loop {loop}; motion falls back to the still or text.");
            loop = null;
        }

        var layers = new List<MuscleMapLayer>();
        void AddRegion(KittenMapRegion region, bool isPrimary)
        {
            if (layers.Any(layer => layer.Region == region)) return;
            if (KittenArtAssets.GetMapFiles(region, isDay) is not { } map) return;
            var missing = fileExists is null
                ? []
                : new[] { map.BaseFile, map.OverlayFile }.Where(file => !fileExists(file)).ToArray();
            if (missing.Length > 0)
            {
                Gap($"Exercise {exerciseId} ({entry.Slug}) {appearance}: missing target map {string.Join(", ", missing)}; {region} is not drawn.");
                return;
            }
            layers.Add(new MuscleMapLayer(region, isPrimary));
        }

        foreach (var region in entry.Primary) AddRegion(region, isPrimary: true);
        foreach (var region in entry.Secondary) AddRegion(region, isPrimary: false);

        return new ExerciseArtResolution(exerciseId, isDay, still, loop, layers, gaps);
    }
}
