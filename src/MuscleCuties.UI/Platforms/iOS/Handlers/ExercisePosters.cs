#if IOS
using CoreGraphics;
using Foundation;
using ImageIO;
using UIKit;

namespace MuscleCuties.UI.Platforms.iOS.Handlers;

/// <summary>Reads the bundled exercise posters at the size they are shown, away from the main thread, and keeps the
/// few most recent ones for the loop views. List tiles keep their own finished pictures.</summary>
internal static class ExercisePosters
{
    private static readonly NSCache Recent = new() { CountLimit = 12 };

    /// <summary>The path of a file bundled from Resources/Raw, or null when the app does not hold it.</summary>
    public static string? PathFor(string? file)
    {
        if (string.IsNullOrWhiteSpace(file)) return null;
        var path = NSBundle.MainBundle.PathForResource(Path.GetFileNameWithoutExtension(file),
            Path.GetExtension(file).TrimStart('.'));
        if (path is not null && File.Exists(path)) return path;
        var direct = Path.Combine(NSBundle.MainBundle.BundlePath, file);
        return File.Exists(direct) ? direct : null;
    }

    /// <summary>Decodes one poster with its longer side at most <paramref name="pixels"/>. Safe off the main thread.</summary>
    public static CGImage? Decode(string file, int pixels)
    {
        if (PathFor(file) is not { } path) return null;
        using var url = NSUrl.FromFilename(path);
        using var source = CGImageSource.FromUrl(url);
        return source?.CreateThumbnail(0, new CGImageThumbnailOptions
        {
            CreateThumbnailFromImageAlways = true,
            MaxPixelSize = pixels,
        });
    }

    /// <summary>A poster decoded before, ready to show at once. Main thread.</summary>
    public static UIImage? Cached(string file, int pixels)
    {
        using var key = new NSString($"{file}|{pixels}");
        return Recent.ObjectForKey(key) as UIImage;
    }

    /// <summary>Returns the poster from the cache or decodes it in the background. Call on the main thread.</summary>
    public static async Task<UIImage?> LoadAsync(string file, int pixels)
    {
        if (Cached(file, pixels) is { } ready) return ready;
        var scale = UIScreen.MainScreen.Scale;
        try
        {
            var image = await Task.Run(() =>
            {
                using var pool = new NSAutoreleasePool();
                using var picture = Decode(file, pixels);
                return picture is null ? null : UIImage.FromImage(picture, scale, UIImageOrientation.Up);
            });
            if (image is null) return null;
            using var key = new NSString($"{file}|{pixels}");
            Recent.SetObjectForKey(image, key);
            return image;
        }
        catch (Exception exception)
        {
            Console.WriteLine($"[ExerciseLoop] poster failed {file}: {exception.GetType().Name}");
            return null;
        }
    }
}
#endif
