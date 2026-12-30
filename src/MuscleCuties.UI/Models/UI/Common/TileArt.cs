using System.Globalization;

namespace MuscleCuties.UI.Models.UI.Common;

/// <summary>One bundled drawing placed on a square tile. Position and size are parts of the tile's side, so a layer
/// may reach over the edge and is cut there. A drawing that is the same in both appearances ships once, as Day. A
/// poster layer is the first frame of an exercise loop, shipped beside the video.</summary>
public sealed record TileArtLayer(string Name, double X, double Y, double Size, double Opacity = 1d, bool IsShared = false,
    bool IsPoster = false)
{
    /// <summary>The bundled file for one appearance; the build turns each SVG into a PNG with this name.</summary>
    public string FileFor(bool isDay) =>
        $"{Name}_{(isDay || IsShared ? "day" : "dusk")}{(IsPoster ? "_poster" : string.Empty)}.png";
}

/// <summary>A small picture made of bundled drawings, bottom layer first. It names no appearance and no size: the
/// view that shows it knows both. Two pictures with the same layers are equal.</summary>
public sealed class TileArt : IEquatable<TileArt>
{
    /// <summary>Creates the picture from its layers.</summary>
    public TileArt(IReadOnlyList<TileArtLayer> layers)
    {
        ArgumentNullException.ThrowIfNull(layers);
        Layers = layers;
        Key = string.Join('|', layers.Select(layer => string.Create(CultureInfo.InvariantCulture,
            $"{layer.Name}{(layer.IsPoster ? "_poster" : string.Empty)}@{layer.X:0.###},{layer.Y:0.###},{layer.Size:0.###},{layer.Opacity:0.##}")));
    }

    /// <summary>The drawings, bottom first.</summary>
    public IReadOnlyList<TileArtLayer> Layers { get; }

    /// <summary>Identity of the picture, used by the cache of drawn tiles.</summary>
    public string Key { get; }

    public bool Equals(TileArt? other) => other is not null && string.Equals(Key, other.Key, StringComparison.Ordinal);
    public override bool Equals(object? obj) => Equals(obj as TileArt);
    public override int GetHashCode() => Key.GetHashCode(StringComparison.Ordinal);
}
