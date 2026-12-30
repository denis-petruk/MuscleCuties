#if IOS
using UIKit;
#endif

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>Closes a sheet when its header is dragged down. Drags that start lower stay with the sheet's own list.</summary>
internal sealed class SheetHeaderSwipe
{
    /// <summary>The strip at the top of a sheet that can be dragged.</summary>
    private const double HeaderHeight = 72;
    private const double CloseDistance = 90;
    private const double CloseVelocity = 700;

    /// <summary>True when a drag this long or this fast means "close".</summary>
    internal static bool ShouldClose(double distance, double velocity) =>
        distance >= CloseDistance || distance > 0 && velocity >= CloseVelocity;

#if IOS
    private UIPanGestureRecognizer? _recognizer;
    private UIView? _view;

    /// <summary>Listens on the sheet's surface; safe to call on every opening.</summary>
    public void Attach(AnimatedModalView sheet, Border surface)
    {
        if (surface.Handler?.PlatformView is not UIView view || ReferenceEquals(view, _view))
            return;

        Detach();
        var sheetReference = new WeakReference<AnimatedModalView>(sheet);
        var surfaceReference = new WeakReference<Border>(surface);
        var recognizer = new UIPanGestureRecognizer(pan =>
        {
            if (sheetReference.TryGetTarget(out var openSheet) && surfaceReference.TryGetTarget(out var card))
                Follow(pan, openSheet, card);
        });
        recognizer.ShouldReceiveTouch = (_, touch) =>
            touch.LocationInView(recognizer.View).Y <= HeaderHeight &&
            sheetReference.TryGetTarget(out var openSheet) && openSheet.CanRequestClose;
        recognizer.ShouldBegin = _ =>
        {
            var velocity = recognizer.VelocityInView(recognizer.View);
            return velocity.Y > 0 && velocity.Y > Math.Abs(velocity.X);
        };
        // A sheet whose header lies inside its scroll view must not scroll instead.
        recognizer.ShouldBeRequiredToFailBy = (_, other) => other is UIPanGestureRecognizer;
        view.AddGestureRecognizer(recognizer);
        _recognizer = recognizer;
        _view = view;
    }

    /// <summary>Stops listening when the sheet leaves the page.</summary>
    public void Detach()
    {
        if (_recognizer is not null)
        {
            _view?.RemoveGestureRecognizer(_recognizer);
            _recognizer.Dispose();
        }

        _recognizer = null;
        _view = null;
    }

    private static void Follow(UIPanGestureRecognizer pan, AnimatedModalView sheet, Border surface)
    {
        var host = pan.View?.Superview;
        var distance = Math.Max(0, (double)pan.TranslationInView(host).Y);
        switch (pan.State)
        {
            case UIGestureRecognizerState.Changed:
                surface.TranslationY = distance;
                break;
            case UIGestureRecognizerState.Ended when ShouldClose(distance, pan.VelocityInView(host).Y):
                sheet.RequestClose();
                // A sheet that stays open, for example while it saves, returns to its place.
                if (sheet.IsOpen) Return(surface);
                break;
            case UIGestureRecognizerState.Ended:
            case UIGestureRecognizerState.Cancelled:
            case UIGestureRecognizerState.Failed:
                Return(surface);
                break;
        }
    }

    private static void Return(Border surface)
    {
        if (MotionSettings.ReduceMotion) surface.TranslationY = 0;
        else _ = surface.TranslateToAsync(0, 0, 200, Easing.CubicOut);
    }
#else
    /// <summary>Only iOS drags sheets.</summary>
    public void Attach(AnimatedModalView sheet, Border surface)
    {
    }

    /// <summary>Nothing to stop.</summary>
    public void Detach()
    {
    }
#endif
}
