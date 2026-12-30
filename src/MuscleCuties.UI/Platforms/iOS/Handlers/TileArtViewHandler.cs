#if IOS
using System.Globalization;
using CoreGraphics;
using Foundation;
using Microsoft.Maui.Handlers;
using MuscleCuties.UI.Controls.Shared;
using MuscleCuties.UI.Models.UI.Common;
using UIKit;

namespace MuscleCuties.UI.Platforms.iOS.Handlers;

/// <summary>Shows a <see cref="TileArtView"/> in a native image view. A tile drawn before appears at once; a new one is
/// drawn on a background thread and shown if the view still asks for it.</summary>
public sealed class TileArtViewHandler : ViewHandler<TileArtView, UIImageView>
{
    // Finished tiles by picture, appearance and pixel size. The system empties the cache when memory is short.
    private static readonly NSCache Tiles = new() { CountLimit = 400 };

    private static readonly PropertyMapper<TileArtView, TileArtViewHandler> ArtMapper = new(ViewMapper)
    {
        [nameof(TileArtView.Art)] = Show,
        [nameof(TileArtView.IsDay)] = Show,
    };

    private string _wanted = string.Empty;

    public TileArtViewHandler() : base(ArtMapper)
    {
    }

    protected override UIImageView CreatePlatformView() => new()
    {
        ContentMode = UIViewContentMode.ScaleAspectFit,
        UserInteractionEnabled = false,
        IsAccessibilityElement = false,
    };

    private static void Show(TileArtViewHandler handler, TileArtView view)
    {
        var side = view.WidthRequest;
        if (view.Art is not { } art || side <= 0)
        {
            handler._wanted = string.Empty;
            handler.PlatformView.Image = null;
            return;
        }

        var isDay = view.IsDay;
        var scale = UIScreen.MainScreen.Scale;
        var key = string.Create(CultureInfo.InvariantCulture, $"{(isDay ? "day" : "dusk")}|{side * scale:0}|{art.Key}");
        if (handler._wanted == key) return;
        handler._wanted = key;
        using var name = new NSString(key);
        if (Tiles.ObjectForKey(name) is UIImage ready)
        {
            handler.PlatformView.Image = ready;
            return;
        }

        handler.PlatformView.Image = null;
        _ = DrawAndShowAsync(handler, art, key, isDay, side, scale);
    }

    private static async Task DrawAndShowAsync(TileArtViewHandler handler, TileArt art, string key, bool isDay, double side, nfloat scale)
    {
        try
        {
            var tile = await Task.Run(() => Draw(art, isDay, side, scale));
            using var name = new NSString(key);
            Tiles.SetObjectforKey(tile, name);
            if (handler._wanted == key && ((IElementHandler)handler).PlatformView is UIImageView shown)
                shown.Image = tile;
        }
        catch (Exception exception)
        {
            // The petal behind the picture stays; the text beside it says what the picture shows.
            Console.WriteLine($"Tile art {key} could not be drawn: {exception}");
        }
    }

    /// <summary>Draws with Core Graphics: UIKit's renderer may only be used on the main thread.</summary>
    private static UIImage Draw(TileArt art, bool isDay, double side, nfloat scale)
    {
        using var pool = new NSAutoreleasePool();
        var pixels = (int)Math.Ceiling(side * scale);
        using var colors = CGColorSpace.CreateDeviceRGB();
        using var canvas = new CGBitmapContext(null, pixels, pixels, 8, 0, colors, CGImageAlphaInfo.PremultipliedLast);
        canvas.InterpolationQuality = CGInterpolationQuality.High;
        foreach (var layer in art.Layers)
        {
            // A missing file leaves its layer out; the rest of the tile still shows. A poster is a large file from
            // Resources/Raw, so it is read at the tile's size.
            var drawing = layer.IsPoster
                ? ExercisePosters.Decode(layer.FileFor(isDay), (int)Math.Ceiling(layer.Size * pixels))
                : UIImage.FromBundle(layer.FileFor(isDay))?.CGImage;
            if (drawing is null)
            {
                Console.WriteLine($"Tile art: {layer.FileFor(isDay)} is not in the app.");
                continue;
            }

            // Core Graphics counts upwards from the bottom edge.
            var size = layer.Size * pixels;
            canvas.SetAlpha((nfloat)layer.Opacity);
            canvas.DrawImage(new CGRect(layer.X * pixels, pixels - layer.Y * pixels - size, size, size), drawing);
        }

        using var picture = canvas.ToImage() ?? throw new InvalidOperationException("The tile canvas gave no image.");
        return UIImage.FromImage(picture, scale, UIImageOrientation.Up);
    }
}
#endif
