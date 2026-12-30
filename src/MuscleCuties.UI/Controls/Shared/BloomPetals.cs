using Microsoft.Maui.Graphics;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>Six soft petals around a point: the shape that opens on a logged day and behind the last check.</summary>
internal static class BloomPetals
{
    private const int Count = 6;
    private const double Opened = 0.6;
    private const float PeakAlpha = 0.55f;

    /// <summary>Opens the petals on a day that was just logged and lets them fade into its mark, or folds them when the
    /// entry was taken out. Nothing is left on screen afterwards.</summary>
    internal static void Play(VisualElement view, bool closes, Action<double> show)
    {
        if (closes)
            LogMotion.Run(view, nameof(BloomPetals), 1, 0, LogMotion.UndoMilliseconds, show);
        else
            LogMotion.Run(view, nameof(BloomPetals), 0, 1, LogMotion.OpenMilliseconds, show);
    }

    /// <summary>Draws one moment of <see cref="Play"/>, from 0 to 1; both ends are empty.</summary>
    internal static void DrawMoment(ICanvas canvas, float x, float y, float inner, float outer, double moment, Color color)
    {
        if (moment is <= 0 or >= 1)
            return;

        var alpha = moment <= Opened ? PeakAlpha : PeakAlpha * (float)((1 - moment) / (1 - Opened));
        Draw(canvas, x, y, inner, outer, (float)Math.Min(moment / Opened, 1), color.WithAlpha(alpha));
    }

    /// <summary>Draws the petals from the inner to the outer radius, <paramref name="open"/> from folded 0 to open 1.</summary>
    internal static void Draw(ICanvas canvas, float x, float y, float inner, float outer, float open, Color color)
    {
        if (open <= 0f)
            return;

        var tip = inner + (outer - inner) * open;
        var half = MathF.PI / Count * open;
        var bend = inner + (tip - inner) * 0.7f;
        canvas.FillColor = color;
        for (var index = 0; index < Count; index++)
        {
            var angle = index * 2f * MathF.PI / Count;
            var petal = new PathF();
            petal.MoveTo(Around(x, y, inner, angle));
            petal.CurveTo(Around(x, y, bend, angle - half), Around(x, y, tip, angle - half * 0.5f), Around(x, y, tip, angle));
            petal.CurveTo(Around(x, y, tip, angle + half * 0.5f), Around(x, y, bend, angle + half), Around(x, y, inner, angle));
            petal.Close();
            canvas.FillPath(petal);
        }
    }

    private static PointF Around(float x, float y, float radius, float angle) =>
        new(x + radius * MathF.Sin(angle), y - radius * MathF.Cos(angle));
}
