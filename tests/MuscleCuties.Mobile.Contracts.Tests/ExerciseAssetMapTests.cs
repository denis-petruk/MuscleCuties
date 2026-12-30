using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.UI.Models.UI.Cycle;
using MuscleCuties.UI.Services.Exercise;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>Typed exercise mapping by catalog exercise id: every exercise has its own loop and poster, no
/// cross-exercise fallback, target map from verified primary muscle, and agreement between the delivery manifest and
/// the images in Resources.</summary>
public sealed class ExerciseAssetMapTests
{
    private static readonly string RepoRoot = FindRepoRoot();
    private static readonly string ImagesRoot = Path.Combine(RepoRoot, "src", "MuscleCuties.UI", "Resources", "Images");
    private static readonly string RawRoot = Path.Combine(RepoRoot, "src", "MuscleCuties.UI", "Resources", "Raw");
    private static readonly string DesignRoot = Path.Combine(RepoRoot, "design-assets");

    // The test source sits inside the repository, so its path finds the root even when the test binaries are built
    // into an artifacts folder outside it. The binary location is only a fallback.
    private static string FindRepoRoot([CallerFilePath] string sourceFile = "")
    {
        foreach (var start in new[] { Path.GetDirectoryName(sourceFile), AppContext.BaseDirectory })
        {
            var directory = start is null ? null : new DirectoryInfo(start);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "src", "MuscleCuties.UI", "MuscleCuties.UI.csproj")))
                    return directory.FullName;
                directory = directory.Parent;
            }
        }
        throw new InvalidOperationException("Repository root was not found.");
    }

    private static string Sha256(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private static Dictionary<int, string> CatalogCodes()
    {
        var path = Path.Combine(RepoRoot, "src", "MuscleCuties.Infrastructure.PostgreSql", "Persistence", "Seed",
            "CanonicalCatalogManifest.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var rows = document.RootElement.GetProperty("entityTypes").EnumerateArray()
            .First(entity => entity.GetProperty("entityType").GetString() == "Exercise")
            .GetProperty("rows").EnumerateArray().ToArray();
        var codes = new Dictionary<int, string>();
        for (var index = 0; index < rows.Length; index++)
            codes[index + 1] = rows[index].GetProperty("catalogCode").GetString()!;
        return codes;
    }

    private static int IdForCode(string code) => CatalogCodes().Single(pair => pair.Value == code).Key;

    private static List<string> ParseCsvLine(string line)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else if (ch == '"')
                {
                    quoted = false;
                }
                else
                {
                    current.Append(ch);
                }
            }
            else if (ch == '"')
            {
                quoted = true;
            }
            else if (ch == ',')
            {
                fields.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(ch);
            }
        }
        fields.Add(current.ToString());
        return fields;
    }

    private static Dictionary<string, Dictionary<string, string>> ReadManifest()
    {
        var lines = File.ReadAllLines(Path.Combine(DesignRoot, "manifest.csv"));
        var header = ParseCsvLine(lines[0].TrimStart('\uFEFF'));
        var rows = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var line in lines.Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var fields = ParseCsvLine(line);
            var row = header.Select((column, index) => (column, value: fields[index]))
                .ToDictionary(pair => pair.column, pair => pair.value, StringComparer.Ordinal);
            rows[row["file"]] = row;
        }
        return rows;
    }

    [Fact]
    public void Every_catalog_exercise_id_resolves_to_its_approved_loop_and_poster()
    {
        var codes = CatalogCodes();
        Assert.Equal(112, codes.Count);
        Assert.Equal(112, ExerciseAssetMap.CatalogExerciseCount);
        Assert.Equal(codes.Keys.Order(), ExerciseAssetMap.All.Select(entry => entry.ExerciseId));
        Assert.Equal(112, ExerciseAssetMap.All.Select(entry => entry.Slug).Distinct(StringComparer.Ordinal).Count());

        foreach (var entry in ExerciseAssetMap.All)
        {
            // Entries coded by the engine keep their own short slug; the rest take the catalog code.
            if (!codes[entry.ExerciseId].StartsWith("ENGINE_", StringComparison.Ordinal))
                Assert.Equal(codes[entry.ExerciseId].ToLowerInvariant(), entry.Slug);
            foreach (var (isDay, appearance) in new[] { (true, "day"), (false, "dusk") })
            {
                var resolved = ExerciseAssetMap.Resolve(entry.ExerciseId, isDay);
                Assert.Equal(entry.ExerciseId, resolved.ExerciseId);
                Assert.Equal(isDay, resolved.IsDay);
                // Only these catalog pairs had byte-identical loops in both themes.
                var sourceId = entry.ExerciseId switch
                {
                    61 => 1, 62 => 11, 66 => 26, 67 => 6, 70 => 40, 71 => 35, 75 => 44,
                    _ => entry.ExerciseId
                };
                var loopSlug = ExerciseAssetMap.Find(sourceId)!.Slug;
                var posterSlug = entry.ExerciseId == 61 ? entry.Slug : loopSlug;
                Assert.Equal($"exercise_{loopSlug}_{appearance}_loop.mp4", resolved.LoopFile);
                Assert.Equal($"exercise_{posterSlug}_{appearance}_poster.png", resolved.StillFile);
                Assert.Equal(resolved.StillFile, resolved.PosterFile);
                Assert.Empty(resolved.Gaps);
            }
        }
        Assert.Equal("rock_climbing", ExerciseAssetMap.Find(60)!.Slug);
        Assert.Equal("dance_cardio", ExerciseAssetMap.Find(104)!.Slug);
    }

    [Fact]
    public void Every_catalog_exercise_ships_its_four_files_in_Raw()
    {
        var missing = ExerciseAssetMap.All
            .SelectMany(entry => new[] { entry.Day, entry.Dusk })
            .SelectMany(files => new[] { files.LoopFile!, files.PosterFile! })
            .Where(file => !File.Exists(Path.Combine(RawRoot, file)))
            .ToList();
        Assert.True(missing.Count == 0, $"Resources/Raw is missing {missing.Count} files: {string.Join(", ", missing.Take(8))}");

        var project = File.ReadAllText(Path.Combine(RepoRoot, "src", "MuscleCuties.UI", "MuscleCuties.UI.csproj"));
        Assert.Contains(@"<MauiAsset Include=""Resources\Raw\**""", project, StringComparison.Ordinal);
    }

    [Fact]
    public void Bundled_exercise_media_has_no_unused_or_duplicate_files()
    {
        var expected = ExerciseAssetMap.All.SelectMany(entry => new[] { entry.Day, entry.Dusk })
            .SelectMany(files => new[] { files.LoopFile!, files.PosterFile! })
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var bundled = Directory.GetFiles(RawRoot, "exercise_*");
        Assert.Equal(expected, bundled.Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Distinct(bundled.Select(Sha256));
    }

    [Fact]
    public void Unknown_exercise_has_no_media()
    {
        var unknown = ExerciseAssetMap.Resolve(999, isDay: true);
        Assert.Null(ExerciseAssetMap.Find(999));
        Assert.False(ExerciseAssetMap.IsCatalogExercise(999));
        Assert.Null(unknown.StillFile);
        Assert.Null(unknown.LoopFile);
        Assert.Empty(unknown.TargetLayers);
        Assert.True(unknown.IsTextOnly);
    }

    [Fact]
    public void Removing_one_asset_falls_back_and_logs_the_gap()
    {
        var still = "exercise_bodyweight_squat_day_poster.png";
        var gaps = new List<string>();
        var removed = ExerciseAssetMap.Resolve(IdForCode("ENGINE_129"), isDay: true,
            fileExists: file => file != still, logGap: gaps.Add);
        Assert.Null(removed.StillFile);
        Assert.True(removed.HasLoop);
        var gap = Assert.Single(gaps);
        Assert.Contains(IdForCode("ENGINE_129").ToString(), gap, StringComparison.Ordinal);
        Assert.Contains(still, gap, StringComparison.Ordinal);

        var loopGaps = new List<string>();
        var loop = "exercise_hack_squat_dusk_loop.mp4";
        var loopRemoved = ExerciseAssetMap.Resolve(IdForCode("ENGINE_122"), isDay: false,
            fileExists: file => file != loop, logGap: loopGaps.Add);
        Assert.True(loopRemoved.HasStill);
        Assert.False(loopRemoved.HasLoop);
        Assert.Contains(loop, Assert.Single(loopGaps), StringComparison.Ordinal);

        var mapGaps = new List<string>();
        foreach (var map in new[] { "map_quads_day.png", "map_base_front_day.png" })
        {
            mapGaps.Clear();
            var mapRemoved = ExerciseAssetMap.Resolve(IdForCode("ENGINE_122"), isDay: true,
                fileExists: file => file != map, logGap: mapGaps.Add);
            Assert.True(mapRemoved.HasStill);
            Assert.DoesNotContain(mapRemoved.TargetLayers, layer => layer.Region == KittenMapRegion.Quads);
            Assert.Contains(mapRemoved.TargetLayers, layer => layer.Region == KittenMapRegion.Glutes);
            Assert.Contains(map, Assert.Single(mapGaps), StringComparison.Ordinal);
        }
    }

    private static string Describe(MuscleMapStack stack) =>
        stack.BaseFile + ":" + string.Join(",", stack.Overlays.Select(overlay =>
            overlay.OverlayFile + (overlay.IsPrimary ? string.Empty : "~")));

    private static string[] Stacks(string exerciseCode, bool isDay) =>
        KittenArtAssets.ComposeMapStacks(ExerciseAssetMap.Resolve(IdForCode(exerciseCode), isDay).TargetLayers, isDay)
            .Select(Describe).ToArray();

    [Fact]
    public void Target_map_comes_from_the_exercise_id_and_appearance()
    {
        var hackSquat = IdForCode("ENGINE_122");
        var day = ExerciseAssetMap.Resolve(hackSquat, isDay: true);
        var dusk = ExerciseAssetMap.Resolve(hackSquat, isDay: false);
        Assert.Equal(new[] { new MuscleMapLayer(KittenMapRegion.Quads, true), new MuscleMapLayer(KittenMapRegion.Glutes, false) },
            day.TargetLayers);
        Assert.Equal(["map_base_front_day.png:map_quads_day.png", "map_base_back_day.png:map_glutes_day.png~"],
            Stacks("ENGINE_122", isDay: true));
        Assert.Equal(["map_base_front_dusk.png:map_quads_dusk.png", "map_base_back_dusk.png:map_glutes_dusk.png~"],
            Stacks("ENGINE_122", isDay: false));
        foreach (var stack in KittenArtAssets.ComposeMapStacks(day.TargetLayers, isDay: true))
        {
            Assert.True(File.Exists(MapSource(stack.BaseFile)));
            foreach (var overlay in stack.Overlays) Assert.True(File.Exists(MapSource(overlay.OverlayFile)));
        }

        // Stacks put secondary overlays under primary ones, bodies front before back.
        Assert.Equal(["map_base_back_dusk.png:map_hamstrings_dusk.png~,map_glutes_dusk.png"], Stacks("ENGINE_101", isDay: false));
        Assert.Equal(["map_base_back_day.png:map_calves_day.png"], Stacks("ENGINE_181", isDay: true));
        Assert.Equal(["map_base_back_day.png:map_lats_day.png"], Stacks("ENGINE_146", isDay: true));
        Assert.Equal(["map_base_back_day.png:map_glutes_day.png~,map_abductors_day.png"], Stacks("ENGINE_134", isDay: true));
        Assert.Equal(["map_base_front_day.png:map_delts_day.png"], Stacks("ENGINE_157", isDay: true));
        Assert.Equal(["map_base_back_day.png:map_upper_back_day.png~,map_delts_day.png"], Stacks("ENGINE_158", isDay: true));
        Assert.Equal(["map_base_front_day.png:map_biceps_day.png~", "map_base_back_day.png:map_lats_day.png"],
            Stacks("ENGINE_142", isDay: true));

        var gaps = new List<string>();
        var unknown = ExerciseAssetMap.Resolve(999, isDay: false, logGap: gaps.Add);
        Assert.Empty(unknown.TargetLayers);
        Assert.True(unknown.IsTextOnly);
        Assert.Contains("999", Assert.Single(gaps), StringComparison.Ordinal);

        foreach (var entry in ExerciseAssetMap.All.Where(entry => entry.Primary.Length > 0))
        {
            foreach (var isDayAppearance in new[] { true, false })
            {
                var resolved = ExerciseAssetMap.Resolve(entry.ExerciseId, isDayAppearance);
                Assert.True(resolved.HasTargetMap, $"missing target map for {entry.ExerciseId}");
                Assert.Equal(entry.Primary.Union(entry.Secondary).Count(), resolved.TargetLayers.Count);
                foreach (var stack in KittenArtAssets.ComposeMapStacks(resolved.TargetLayers, isDayAppearance))
                {
                    Assert.True(File.Exists(MapSource(stack.BaseFile)));
                    foreach (var overlay in stack.Overlays) Assert.True(File.Exists(MapSource(overlay.OverlayFile)));
                }
            }
        }
    }

    // The build turns each map SVG into a PNG with the same name.
    private static string MapSource(string file) => Path.Combine(ImagesRoot, Path.ChangeExtension(file, ".svg"));

    [Fact]
    public void Every_mapped_region_has_its_body_and_overlay_and_agrees_with_the_manifest()
    {
        var manifest = ReadManifest();
        var regions = ExerciseAssetMap.All.SelectMany(entry => entry.Primary.Concat(entry.Secondary)).Distinct().ToArray();
        Assert.Equal(Enum.GetValues<KittenMapRegion>().Order(), regions.Order());

        var expected = new SortedSet<string>(StringComparer.Ordinal);
        var overlays = new List<string>();
        foreach (var region in regions)
        foreach (var appearance in new[] { "day", "dusk" })
        {
            var map = KittenArtAssets.GetMapFiles(region, appearance == "day");
            Assert.NotNull(map);
            overlays.Add(map!.OverlayFile);
            foreach (var file in new[] { map.BaseFile, map.OverlayFile })
            {
                var name = Path.ChangeExtension(file, ".svg");
                expected.Add(name);
                var row = manifest[$"{appearance}/{name}"];
                Assert.Equal("map", row["kind"]);
                Assert.Equal(appearance, row["appearance"]);
                Assert.Equal(row["sha256"], Sha256(MapSource(file)));
                Assert.Equal(row["sha256"], Sha256(Path.Combine(DesignRoot, appearance, name)));
                Assert.Contains("viewBox=\"0 0 482 482\"", File.ReadAllText(MapSource(file)), StringComparison.Ordinal);
            }
        }

        // RearDelts reuses the shoulder overlay of Delts on the back body, so two overlays repeat by design.
        Assert.Equal(overlays.Count - 2, overlays.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(expected.ToArray(), Directory.GetFiles(ImagesRoot, "map_*").Select(path => Path.GetFileName(path))
            .Order(StringComparer.Ordinal).ToArray());
    }

    // Planning group names that a display region may stand for. RearDelts uses the shoulder overlay on the back body,
    // so the planning group "Delts" counts for it; the catalog "SideShoulders" does not, because it names the side head.
    private static string[] SourceNames(KittenMapRegion region) => region switch
    {
        KittenMapRegion.Chest => ["Chest"],
        KittenMapRegion.UpperBack => ["UpperBack"],
        KittenMapRegion.Delts => ["Delts", "SideShoulders", "FrontShoulders"],
        KittenMapRegion.RearDelts => ["Delts", "RearShoulders"],
        KittenMapRegion.Biceps => ["Biceps"],
        KittenMapRegion.Triceps => ["Triceps"],
        KittenMapRegion.Core => ["Core", "Abs"],
        KittenMapRegion.Glutes => ["Glutes", "GluteMax"],
        KittenMapRegion.Quads => ["Quads"],
        KittenMapRegion.Hamstrings => ["Hamstrings"],
        KittenMapRegion.Calves => ["Calves"],
        KittenMapRegion.Adductors => ["Adductors"],
        KittenMapRegion.Abductors => ["Abductors", "GluteMed"],
        KittenMapRegion.Lats => ["Lats"],
        _ => []
    };

    [Fact]
    public void Display_regions_agree_with_the_catalog_or_planning_data_and_disagreements_are_pinned()
    {
        var path = Path.Combine(RepoRoot, "src", "MuscleCuties.Infrastructure.PostgreSql", "Persistence", "Seed",
            "CanonicalCatalogManifest.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement[] Rows(string type) => document.RootElement.GetProperty("entityTypes").EnumerateArray()
            .First(entity => entity.GetProperty("entityType").GetString() == type)
            .GetProperty("rows").EnumerateArray().ToArray();
        var groups = Rows("WorkoutMuscleGroup").ToDictionary(row => row.GetProperty("sourceId").GetInt32(),
            row => row.GetProperty("name").GetString()!);
        var planning = Rows("ExerciseMuscleContribution").ToLookup(row => row.GetProperty("exerciseId").GetInt32(),
            row => (Name: groups[row.GetProperty("muscleGroupId").GetInt32()],
                Direct: row.GetProperty("fraction").GetDecimal() == 1m));
        var exercises = Rows("Exercise");

        var withoutMap = new List<string>();
        var disagreements = new List<string>();
        // The catalog calls the outer hip "Glutes" and the lats "UpperBack"; the drawing follows the movement.
        var anatomy = new Dictionary<string, KittenMapRegion>(StringComparer.Ordinal)
        {
            ["cable_hip_abduction"] = KittenMapRegion.Abductors,
            ["assisted_pull_up"] = KittenMapRegion.Lats
        };
        foreach (var entry in ExerciseAssetMap.All)
        {
            var row = exercises[entry.ExerciseId - 1];
            var catalogPrimary = ((MuscleGroup)row.GetProperty("primaryMuscle").GetInt32()).ToString();
            var catalogSecondary = row.GetProperty("secondaryMuscles").GetString()!
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var contributions = row.TryGetProperty("planningDefinitionSourceId", out var source) &&
                source.ValueKind == JsonValueKind.Number
                    ? planning[source.GetInt32()].ToArray()
                    : [];
            if (entry.Primary.Length == 0)
            {
                withoutMap.Add(entry.Slug);
                continue;
            }

            if (!entry.Primary.Any(region => SourceNames(region).Contains(catalogPrimary)))
                disagreements.Add(entry.Slug);
            foreach (var region in entry.Primary)
            {
                var names = SourceNames(region);
                Assert.True(names.Contains(catalogPrimary) ||
                    contributions.Any(contribution => contribution.Direct && names.Contains(contribution.Name)) ||
                    (anatomy.TryGetValue(entry.Slug, out var drawn) && drawn == region),
                    $"{entry.Slug}: primary {region} is not the catalog primary or a direct planning contribution");
            }
            foreach (var region in entry.Secondary)
            {
                var names = SourceNames(region);
                Assert.True(names.Contains(catalogPrimary) || catalogSecondary.Any(names.Contains) ||
                    contributions.Any(contribution => names.Contains(contribution.Name)),
                    $"{entry.Slug}: secondary {region} is not named by the catalog or planning data");
            }
        }

        // Known source disagreements, decided by the owner in evidence/overnight/muscle-data-review.md.
        Assert.Equal(["lat_pulldown", "reverse_pec_deck", "cable_hip_abduction", "assisted_pull_up"], disagreements);
        // No region draws the obliques, and cardio, yoga and breathing entries (84 to 104) light no muscle.
        Assert.Equal(new[] { "pallof_press", "side_plank", "cable_woodchop" }
            .Concat(ExerciseAssetMap.All.Where(entry => entry.ExerciseId is >= 84 and <= 104).Select(entry => entry.Slug)),
            withoutMap);
    }

    [Fact]
    public void Squat_art_is_its_own_poster_and_not_the_leg_press_one()
    {
        foreach (var isDay in new[] { true, false })
        {
            var squat = ExerciseAssetMap.Resolve(IdForCode("ENGINE_129"), isDay).StillFile!;
            var legPress = ExerciseAssetMap.Resolve(IdForCode("ENGINE_123"), isDay).StillFile!;
            var appearance = isDay ? "day" : "dusk";
            Assert.Equal($"exercise_bodyweight_squat_{appearance}_poster.png", squat);
            Assert.Equal($"exercise_leg_press_{appearance}_poster.png", legPress);
            Assert.NotEqual(Sha256(Path.Combine(RawRoot, squat)), Sha256(Path.Combine(RawRoot, legPress)));
        }
    }
}
