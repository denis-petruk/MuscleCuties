namespace MuscleCuties.UI.Controls.Shared;

/// <summary>The one short tween behind every logging answer. It runs beside the tap and never blocks it; a newer one
/// takes over from where the last one stands. Reduce Motion, or a view that is not on screen yet, shows the end at once.</summary>
internal static class LogMotion
{
    /// <summary>A mark that draws itself.</summary>
    internal const uint DrawMilliseconds = 320;
    /// <summary>The richer moments: petals opening, water rising.</summary>
    internal const uint OpenMilliseconds = 600;
    /// <summary>Taking something back, shorter than logging it.</summary>
    internal const uint UndoMilliseconds = 180;
    private const uint FrameMilliseconds = 16;

    /// <summary>Moves a drawn value to its end. <paramref name="show"/> receives every step and always the last one.</summary>
    internal static void Run(VisualElement view, string name, double from, double to, uint milliseconds, Action<double> show)
    {
        view.AbortAnimation(name);
        if (MotionSettings.ReduceMotion)
        {
            show(to);
            return;
        }

        if (!view.IsLoaded)
        {
            show(to);
            return;
        }

        view.Animate(name, show, from, to, FrameMilliseconds, milliseconds, Easing.CubicOut);
    }
}
