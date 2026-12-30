using System.Collections.Concurrent;
using MuscleCuties.UI.Models.UI.Common;
using MuscleCuties.UI.Models.UI.Cycle;

namespace MuscleCuties.UI.Services.Exercise;

/// <summary>The one picture every exercise list uses: the poster of the exercise's own loop. An id outside the catalog shows the plain body, never a muscle it does not train.</summary>
public static class ExerciseTileArt
{
    private const double Canvas = 482d;
    // The plain body is framed from the ears to the hips.
    private const double Window = 276d;
    private const double Left = 103d;
    private const double Top = 12d;
    private const double SecondaryOpacity = 0.6d;
    private static readonly TileArt PlainBody = new(Body(false, [], [], -Left / Window, -Top / Window, Canvas / Window).ToList());
    private static readonly ConcurrentDictionary<int, TileArt> Tiles = new();
    private static readonly ConcurrentDictionary<int, TileArt> Figures = new();

    /// <summary>The list tile of one exercise: its own poster.</summary>
    public static TileArt ForExercise(int exerciseId) => Tiles.GetOrAdd(exerciseId, static id =>
        ExerciseAssetMap.Find(id) is { } entry
            ? new TileArt([new TileArtLayer($"exercise_{entry.PosterSlug}", 0d, 0d, 1d, IsPoster: true)])
            : PlainBody);

    /// <summary>One picture per session of a week, in the same order: the poster of the session's own first exercise,
    /// a different one where it can. A session without a catalog exercise stays text.</summary>
    public static IReadOnlyList<TileArt?> ForWeek(IReadOnlyList<IReadOnlyList<int>> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        var used = new HashSet<int>();
        var pictures = new List<TileArt?>();
        foreach (var session in sessions)
        {
            var known = session.Where(id => ExerciseAssetMap.Find(id) is not null).ToList();
            if (known.Count == 0)
            {
                pictures.Add(null);
                continue;
            }

            var own = known.Find(id => !used.Contains(id));
            if (own == 0) own = known[0];
            used.Add(own);
            pictures.Add(ForExercise(own));
        }

        return pictures;
    }

    /// <summary>The whole figure for the large picture of an exercise without a still: the front, the back, or both side
    /// by side when it works muscles on both.</summary>
    public static TileArt ForFigure(int exerciseId) => Figures.GetOrAdd(exerciseId, static id =>
    {
        var entry = ExerciseAssetMap.Find(id);
        var regions = (entry?.Primary ?? []).Concat(entry?.Secondary ?? []).ToList();
        var sides = regions.Select(KittenArtAssets.IsBackRegion).Distinct().Order().ToList();
        if (sides.Count == 0) sides.Add(false);
        // A body is half as wide as its canvas, so two canvases a half apart stand next to each other.
        return new TileArt(sides.SelectMany((isBack, index) => Body(isBack, entry?.Primary ?? [], entry?.Secondary ?? [],
            sides.Count == 1 ? 0d : index == 0 ? -0.25d : 0.25d, 0d, 1d)).ToList());
    });

    // The body, then the helping muscles, then the main ones on top.
    private static IEnumerable<TileArtLayer> Body(bool isBack, IEnumerable<KittenMapRegion> primary,
        IEnumerable<KittenMapRegion> secondary, double x, double y, double size)
    {
        yield return new TileArtLayer(isBack ? "map_base_back" : "map_base_front", x, y, size);
        foreach (var region in secondary.Where(region => KittenArtAssets.IsBackRegion(region) == isBack))
            yield return new TileArtLayer(KittenArtAssets.OverlayName(region), x, y, size, SecondaryOpacity);
        foreach (var region in primary.Where(region => KittenArtAssets.IsBackRegion(region) == isBack))
            yield return new TileArtLayer(KittenArtAssets.OverlayName(region), x, y, size);
    }
}
