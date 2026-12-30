using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;

namespace MuscleCuties.UI.Models.UI.Cycle;

/// <summary>The approved companion poses selected for the ready workout and retained surfaces.</summary>
public enum KittenArtPose
{
    Wave,
    Strength,
    Calendar,
    Progress,
    Meal,
    Lock,
    Comfort,
    Rest,
    Trophy
}

/// <summary>Muscle map regions with their own overlay. Abductors is the outer hip: the catalog's gluteus medius.
/// RearDelts uses the shoulder overlay on the back body; no separate rear-delt artwork exists yet.</summary>
public enum KittenMapRegion
{
    Quads,
    Hamstrings,
    Glutes,
    Calves,
    Chest,
    Core,
    UpperBack,
    Abductors,
    Adductors,
    Lats,
    Delts,
    Biceps,
    Triceps,
    RearDelts
}

/// <summary>One composed muscle map: the body and the highlighted region. Both files share one canvas, so they
/// stack without offsets, and they travel together so a body never shows without its highlight.</summary>
public sealed record MuscleMapFiles(string BaseFile, string OverlayFile);

/// <summary>One highlighted region. Primary targets draw at full strength, secondary targets lighter.</summary>
public sealed record MuscleMapLayer(KittenMapRegion Region, bool IsPrimary);

/// <summary>One overlay file drawn on a body; the flag selects full or secondary strength.</summary>
public sealed record MuscleMapOverlay(string OverlayFile, bool IsPrimary);

/// <summary>One body with every overlay stacked on it, in draw order (secondary first, primary on top).</summary>
public sealed record MuscleMapStack(string BaseFile, IReadOnlyList<MuscleMapOverlay> Overlays);

/// <summary>Approved exercise identity mapping. A missing or unapproved entry keeps text and technique media.</summary>
public sealed record KittenExerciseArt(
    KittenArtPose? Pose,
    KittenMapRegion? PrimaryMap,
    KittenMapRegion? SecondaryMap,
    bool UsesTextAndMediaFallback);

/// <summary>Tracks the single cached art file for one mounted companion control.</summary>
public sealed class AdaptiveKittenArtState
{
    public KittenArtPose Pose { get; private set; } = KittenArtPose.Calendar;
    public string AssetKey { get; private set; } = CyclePhaseAssets.NeutralAssetKey;
    public string CurrentFile { get; private set; } =
        KittenArtAssets.GetAssetFile(KittenArtPose.Calendar, CyclePhaseAssets.NeutralAssetKey);
    public bool IsNeutral => AssetKey == CyclePhaseAssets.NeutralAssetKey;

    public string Update(KittenArtPose pose, string? assetKey)
    {
        Pose = pose;
        AssetKey = KittenArtAssets.ResolveAssetKey(assetKey);
        CurrentFile = KittenArtAssets.GetAssetFile(pose, AssetKey);
        return CurrentFile;
    }

    public string WithdrawPrivacy() => Update(Pose, null);
}

/// <summary>Resolves one approved companion pose, exercise map and adaptive palette key to a bundled image file.
/// Unknown, hidden or unresolved contexts fall back to the non-disclosing neutral artwork.</summary>
public static class KittenArtAssets
{
    public const string CalendarPrefix = "bloom_calendar_";

    private static readonly Dictionary<(string Name, string Equipment), KittenExerciseArt> ExerciseArt =
        new(new ExerciseIdentityComparer())
        {
            [("Hip thrust", "Machine")] = new(null, KittenMapRegion.Glutes, null, true),
            [("Leg press", "Machine")] = new(null, KittenMapRegion.Quads, KittenMapRegion.Glutes, true),
            [("Seated row", "Cable")] = new(null, null, null, true),
            [("Chest press", "Machine")] = new(null, null, null, true),
            [("Leg curl", "Machine")] = new(null, KittenMapRegion.Hamstrings, null, false),
            [("Hip abduction", "Machine")] = new(null, null, null, true),
            [("Bodyweight squat", "Bodyweight")] = new(null, KittenMapRegion.Quads, null, false),
            [("Wall push-up", "Bodyweight")] = new(null, null, null, true),
            [("Glute bridge", "Bodyweight")] = new(null, KittenMapRegion.Glutes, null, false),
            [("Bird dog", "Bodyweight")] = new(null, null, null, true),
            [("Hack squat", "Machine")] = new(null, KittenMapRegion.Quads, null, false),
            [("Calf raise", "Standing")] = new(null, KittenMapRegion.Calves, null, false)
        };

    public static string ResolveAssetKey(string? assetKey) =>
        assetKey is CyclePhaseAssets.RoseAssetKey
            or CyclePhaseAssets.SageAssetKey
            or CyclePhaseAssets.HoneyAssetKey
            or CyclePhaseAssets.PlumAssetKey
            ? assetKey
            : CyclePhaseAssets.NeutralAssetKey;

    public static string GetAssetFile(KittenArtPose pose, string? assetKey) =>
        $"{PosePrefix(pose)}{ResolveAssetKey(assetKey)}.png";

    public static string GetVisibleAssetFile(KittenArtPose pose, bool isVisible, CyclePhase phase) =>
        GetAssetFile(pose, CyclePhaseAssets.ResolveAssetKey(isVisible, phase));

    /// <summary>The body and overlay for one region and appearance; the build turns each SVG into a PNG with this
    /// name. An unknown region returns null so callers stay on text.</summary>
    public static MuscleMapFiles? GetMapFiles(KittenMapRegion region, bool isDay)
    {
        if (RegionArt(region) is not var (side, key)) return null;
        var appearance = isDay ? "day" : "dusk";
        return new MuscleMapFiles($"map_base_{side}_{appearance}.png", $"map_{key}_{appearance}.png");
    }

    /// <summary>True when the region is drawn on the back body.</summary>
    public static bool IsBackRegion(KittenMapRegion region) => RegionArt(region)?.Side == "back";

    /// <summary>The overlay's drawing name, without appearance and file type.</summary>
    public static string OverlayName(KittenMapRegion region) => RegionArt(region) is var (_, key)
        ? $"map_{key}" : throw new ArgumentOutOfRangeException(nameof(region), region, "The region has no drawing.");

    /// <summary>Stacks the layers onto their bodies, front before back, each body carrying only its own overlays.
    /// A region listed as both primary and secondary counts as primary. Empty when no layer resolves.</summary>
    public static IReadOnlyList<MuscleMapStack> ComposeMapStacks(IEnumerable<MuscleMapLayer> layers, bool isDay)
    {
        var appearance = isDay ? "day" : "dusk";
        var byRegion = layers.GroupBy(layer => layer.Region)
            .Select(group => new MuscleMapLayer(group.Key, group.Any(layer => layer.IsPrimary)))
            .OrderBy(layer => layer.Region)
            .ToList();
        var stacks = new List<MuscleMapStack>();
        foreach (var side in new[] { "front", "back" })
        {
            var overlays = byRegion
                .Where(layer => RegionArt(layer.Region)?.Side == side)
                .OrderBy(layer => layer.IsPrimary) // secondary first, so primary draws on top
                .Select(layer => new MuscleMapOverlay(GetMapFiles(layer.Region, isDay)!.OverlayFile, layer.IsPrimary))
                .ToList();
            if (overlays.Count > 0)
                stacks.Add(new MuscleMapStack($"map_base_{side}_{appearance}.png", overlays));
        }
        return stacks;
    }

    public static KittenExerciseArt? GetExerciseArt(string? exerciseName, string? equipment)
    {
        if (string.IsNullOrWhiteSpace(exerciseName) || string.IsNullOrWhiteSpace(equipment))
            return null;

        return ExerciseArt.TryGetValue((exerciseName.Trim(), equipment.Trim()), out var art) ? art : null;
    }

    public static string? GetExercisePoseFile(string? exerciseName, string? equipment, string? assetKey)
    {
        var art = GetExerciseArt(exerciseName, equipment);
        return art?.Pose is { } pose ? GetAssetFile(pose, assetKey) : null;
    }

    public static MuscleMapFiles? GetExerciseMapFiles(string? exerciseName, string? equipment,
        bool isDay, bool secondary = false)
    {
        var art = GetExerciseArt(exerciseName, equipment);
        var region = secondary ? art?.SecondaryMap : art?.PrimaryMap;
        return region is { } value ? GetMapFiles(value, isDay) : null;
    }

    private static string PosePrefix(KittenArtPose pose) => pose switch
    {
        KittenArtPose.Wave => "bloom_wave_",
        KittenArtPose.Strength => "bloom_strength_",
        KittenArtPose.Calendar => CalendarPrefix,
        KittenArtPose.Progress => "bloom_progress_",
        KittenArtPose.Meal => "bloom_meal_",
        KittenArtPose.Lock => "bloom_lock_",
        KittenArtPose.Comfort => "bloom_comfort_",
        KittenArtPose.Rest => "bloom_rest_",
        KittenArtPose.Trophy => "bloom_trophy_",
        _ => throw new ArgumentOutOfRangeException(nameof(pose), pose, "Unapproved kit pose.")
    };

    // Delts sit on the outer shoulder of the front body, and abductors wrap the hips of the back body. The rear
    // delts reuse the shoulder overlay on the back body.
    private static (string Side, string Key)? RegionArt(KittenMapRegion region) => region switch
    {
        KittenMapRegion.Chest => ("front", "chest"),
        KittenMapRegion.Core => ("front", "core"),
        KittenMapRegion.Biceps => ("front", "biceps"),
        KittenMapRegion.Quads => ("front", "quads"),
        KittenMapRegion.Adductors => ("front", "adductors"),
        KittenMapRegion.Delts => ("front", "delts"),
        KittenMapRegion.RearDelts => ("back", "delts"),
        KittenMapRegion.Glutes => ("back", "glutes"),
        KittenMapRegion.Hamstrings => ("back", "hamstrings"),
        KittenMapRegion.Lats => ("back", "lats"),
        KittenMapRegion.UpperBack => ("back", "upper_back"),
        KittenMapRegion.Triceps => ("back", "triceps"),
        KittenMapRegion.Calves => ("back", "calves"),
        KittenMapRegion.Abductors => ("back", "abductors"),
        _ => null
    };

    private sealed class ExerciseIdentityComparer : IEqualityComparer<(string Name, string Equipment)>
    {
        public bool Equals((string Name, string Equipment) x, (string Name, string Equipment) y) =>
            string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Equipment, y.Equipment, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Name, string Equipment) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Equipment));
    }
}
