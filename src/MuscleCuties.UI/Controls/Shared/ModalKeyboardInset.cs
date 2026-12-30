using System.Runtime.CompilerServices;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>
/// Reports how much of the window the on-screen keyboard covers.
/// </summary>
/// <remarks>
/// A sheet is anchored to the bottom of the window, so an open keyboard covered the lower part of it:
/// the food picker's result list and the meal editor's commit button sat under the keys. The sheet
/// frame asks this tracker for the overlap and shortens itself by that amount, which makes the
/// sheet's own scroll body reachable instead of covering it. Tracking lives here rather than in each
/// sheet so every modal gets the same treatment from the same numbers.
/// </remarks>
public static class ModalKeyboardInset
{
    private static readonly List<Action<double>> Subscribers = [];
    private const double SmallestKeyboard = 100;
    private static double _current;
    private static bool _observing;

    /// <summary>The overlap in device-independent units; 0 when the keyboard is hidden.</summary>
    public static double Current => Volatile.Read(ref _current);

    /// <summary>Whether any part of a keyboard is on screen, also the thin strip of a hardware keyboard.</summary>
    public static bool IsKeyboardUp { get; private set; }

    /// <summary>Subscribes a sheet; the callback fires on every change and once immediately.</summary>
    public static void Subscribe(Action<double> onChanged)
    {
        if (!Subscribers.Contains(onChanged))
            Subscribers.Add(onChanged);

        StartObserving();
        onChanged(Current);
    }

    /// <summary>Unsubscribes a sheet that closed.</summary>
    public static void Unsubscribe(Action<double> onChanged) => Subscribers.Remove(onChanged);

    /// <summary>Starts listening for keyboard frame changes once, so every open sheet shares one observation. A sheet asks
    /// for it when it is loaded, so the keyboard is known before the first opening.</summary>
    public static void StartObserving()
    {
#if IOS
        if (_observing)
            return;

        _observing = true;
        UIKit.UIKeyboard.Notifications.ObserveWillChangeFrame((_, args) => OnWillChangeFrame(args));
        UIKit.UIKeyboard.Notifications.ObserveWillHide((_, _) =>
        {
            IsKeyboardUp = false;
            Publish(0);
        });
#endif
    }

#if IOS
    /// <summary>Turns the keyboard's frame into the overlap with the app window, which is the amount a sheet has to give</summary>
    /// up rather than the keyboard's raw height.</summary>
    private static void OnWillChangeFrame(UIKit.UIKeyboardEventArgs args)
    {
        var screen = UIKit.UIApplication.SharedApplication.ConnectedScenes
            .OfType<UIKit.UIWindowScene>()
            .SelectMany(scene => scene.Windows)
            .FirstOrDefault(window => window.IsKeyWindow);

        if (screen is null)
        {
            return;
        }

        // UIKit reports the keyboard frame and the scene bounds in the same point coordinate
        // space; converting by the screen scale applied only a fraction of the overlap.
        var frame = args.FrameEnd;
        var overlap = screen.Bounds.Height - frame.Top;
        IsKeyboardUp = overlap > 0;
        // With a hardware keyboard only a thin shortcut strip is left, and it covers nothing a sheet needs.
        Publish(overlap >= SmallestKeyboard ? overlap : 0);
    }
#endif

    /// <summary>Tells every open sheet how much of its bottom the keyboard now covers.</summary>
    private static void Publish(double overlap)
    {
        if (Math.Abs(overlap - Current) < 0.5)
            return;

        Volatile.Write(ref _current, overlap);

        foreach (var subscriber in Subscribers.ToArray())
            subscriber(overlap);
    }
}
