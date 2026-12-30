using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using MuscleCuties.UI.Models.UI.Cycle;
using MuscleCuties.UI.Services.Exercise;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>The tiles of the exercise lists: every catalog exercise shows the poster of its own loop, and the large
/// fallback figure lights only the muscles the exercise trains.</summary>
public sealed class ExerciseTileArtTests
{
    private static readonly string ImagesRoot = Path.Combine(RepoRoot(), "src", "MuscleCuties.UI", "Resources", "Images");

    [Fact]
    public void The_muscles_of_the_fallback_figure_lie_wholly_inside_the_tile()
    {
        foreach (var entry in ExerciseAssetMap.All.Where(entry => entry.Primary.Length > 0))
        {
            foreach (var layer in ExerciseTileArt.ForFigure(entry.ExerciseId).Layers.Where(layer => !layer.Name.StartsWith("map_base_", StringComparison.Ordinal)))
            {
                foreach (var isDay in new[] { true, false })
                    Assert.True(File.Exists(Path.Combine(ImagesRoot, Path.ChangeExtension(layer.FileFor(isDay), ".svg"))), layer.Name);
                var (left, top, right, bottom) = Bounds(Path.Combine(ImagesRoot, Path.ChangeExtension(layer.FileFor(isDay: true), ".svg")));
                Assert.True(layer.X + (left / 482d * layer.Size) >= 0d && layer.Y + (top / 482d * layer.Size) >= 0d &&
                            layer.X + (right / 482d * layer.Size) <= 1d && layer.Y + (bottom / 482d * layer.Size) <= 1d,
                    $"{entry.Slug}: {layer.Name}");
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(999_999)]
    public void An_id_outside_the_catalog_shows_the_plain_body(int exerciseId)
    {
        Assert.Equal("map_base_front", Assert.Single(ExerciseTileArt.ForExercise(exerciseId).Layers).Name);
        Assert.Equal("map_base_front", Assert.Single(ExerciseTileArt.ForFigure(exerciseId).Layers).Name);
    }

    [Fact]
    public void The_large_figure_shows_both_sides_when_both_work()
    {
        // Push-up: chest and core in front, triceps behind.
        var layers = ExerciseTileArt.ForFigure(42).Layers;

        Assert.Equal(["map_base_front", "map_core", "map_chest", "map_base_back", "map_triceps"], layers.Select(layer => layer.Name));
        Assert.Equal([-0.25, -0.25, -0.25, 0.25, 0.25], layers.Select(layer => layer.X));
        Assert.True(layers.Single(layer => layer.Name == "map_core").Opacity < 1d);
    }

    // The overlays use absolute M, L, C, Q, H and V commands only.
    private static (double Left, double Top, double Right, double Bottom) Bounds(string file)
    {
        List<double> xs = [], ys = [];
        foreach (Match path in Regex.Matches(File.ReadAllText(file), " d=\"([^\"]+)\""))
        {
            foreach (Match command in Regex.Matches(path.Groups[1].Value, "([MLCQHV])([^A-Za-z]*)"))
            {
                var numbers = Regex.Matches(command.Groups[2].Value, @"-?\d*\.?\d+")
                    .Select(number => double.Parse(number.Value, CultureInfo.InvariantCulture)).ToList();
                if (command.Groups[1].Value != "V") xs.AddRange(numbers.Where((_, index) => command.Groups[1].Value == "H" || index % 2 == 0));
                if (command.Groups[1].Value != "H") ys.AddRange(numbers.Where((_, index) => command.Groups[1].Value == "V" || index % 2 == 1));
            }
        }
        return (xs.Min(), ys.Min(), xs.Max(), ys.Max());
    }

    private static string RepoRoot([CallerFilePath] string sourceFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourceFile)!, "..", ".."));

    [Fact]
    public void AWeekShowsADifferentPosterPerSessionAndNoneForASessionWithoutAnExercise()
    {
        var week = ExerciseTileArt.ForWeek([[31, 3], [3, 8], [17], [999_999], [3]]);

        Assert.Equal(["exercise_pull_up", "exercise_b_stance_hip_thrust", "exercise_hack_squat", null, "exercise_b_stance_hip_thrust"],
            week.Select(art => art is null ? null : Assert.Single(art.Layers).Name));
    }

    [Fact]
    public void A_list_tile_uses_the_exercises_own_poster()
    {
        foreach (var entry in ExerciseAssetMap.All)
        {
            var layer = Assert.Single(ExerciseTileArt.ForExercise(entry.ExerciseId).Layers);
            Assert.Equal($"{layer.Name}_day_poster.png", entry.Day.PosterFile);
            Assert.True(layer.IsPoster, entry.Slug);
        }
    }
}
