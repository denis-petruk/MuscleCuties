using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using MuscleCuties.UI.Controls.Shared;
using MuscleCuties.UI.Models.UI.Cycle;
using MuscleCuties.UI.Resources.Styles;

namespace MuscleCuties.UI.Controls.Cycle;

/// <summary>B13 phase orbit: a petal disc surrounded by one dot per estimated cycle day, tinted with the cycle-scoped
/// phase key fills. Today's dot is the accent dot; unknown timing draws a neutral ring with no marked day.</summary>
public sealed class CyclePhaseOrbitView : GraphicsView, IDrawable
{
    public static readonly BindableProperty DaysProperty = BindableProperty.Create(
        nameof(Days), typeof(IEnumerable<CycleOrbitDay>), typeof(CyclePhaseOrbitView), null,
        propertyChanged: (view, _, _) => ((CyclePhaseOrbitView)view).Invalidate());

    public static readonly BindableProperty HasDayProperty = BindableProperty.Create(
        nameof(HasDay), typeof(bool), typeof(CyclePhaseOrbitView), false,
        propertyChanged: (view, _, _) => ((CyclePhaseOrbitView)view).Invalidate());

    public static readonly BindableProperty DayAnswerProperty = BindableProperty.Create(
        nameof(DayAnswer), typeof(CycleDayAnswer), typeof(CyclePhaseOrbitView), null,
        propertyChanged: (view, _, _) => ((CyclePhaseOrbitView)view).AnswerToday());

    private const int NeutralDots = 28;
    private readonly ThemeChangeObserver _themeObserver;
    private double _petals;

    /// <summary>Wires the orbit to repaint when its data or the appearance changes.</summary>
    public CyclePhaseOrbitView()
    {
        Drawable = this;
        InputTransparent = true;
        _themeObserver = new ThemeChangeObserver(_ => Invalidate());
    }

    /// <summary>The cycle days to draw around the ring.</summary>
    public IEnumerable<CycleOrbitDay>? Days
    {
        get => (IEnumerable<CycleOrbitDay>?)GetValue(DaysProperty);
        set => SetValue(DaysProperty, value);
    }

    /// <summary>True when the cycle timing is known and one day is marked as today.</summary>
    public bool HasDay
    {
        get => (bool)GetValue(HasDayProperty);
        set => SetValue(HasDayProperty, value);
    }

    /// <summary>The day that was just logged; petals open around today's dot when it is today.</summary>
    public CycleDayAnswer? DayAnswer
    {
        get => (CycleDayAnswer?)GetValue(DayAnswerProperty);
        set => SetValue(DayAnswerProperty, value);
    }

    private void AnswerToday()
    {
        if (DayAnswer is { } answer && answer.Date == DateTime.Today)
            BloomPetals.Play(this, answer.IsRemoved, moment =>
            {
                _petals = moment;
                Invalidate();
            });
    }

    /// <summary>Observes the app theme only while the orbit is on screen.</summary>
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        if (Handler is null)
            _themeObserver.Detach();
        else
            _themeObserver.Attach();
    }

    /// <summary>Draws the petal disc, the ring of day dots and today's accent dot.</summary>
    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        var size = Math.Min(dirtyRect.Width, dirtyRect.Height);
        if (size < 40f)
            return;

        var centerX = dirtyRect.X + dirtyRect.Width / 2f;
        var centerY = dirtyRect.Y + dirtyRect.Height / 2f;
        var innerRadius = size * 94f / 250f;
        var ringRadius = size * 108f / 250f;
        var dotRadius = size * 5.5f / 250f;
        var currentRadius = size * 10f / 250f;
        var ringWidth = size * 3f / 250f;

        var tokens = AppThemeResources.CurrentTokens;
        canvas.FillColor = tokens.Petal;
        canvas.FillCircle(centerX, centerY, innerRadius);

        var days = Days?.ToList() ?? [];
        if (!HasDay || days.Count == 0)
        {
            canvas.FillColor = tokens.Hairline;
            for (var index = 0; index < NeutralDots; index++)
                DrawDot(canvas, centerX, centerY, ringRadius, index, NeutralDots, dotRadius);
            return;
        }

        // Behind the dots, so the petals cover no other day.
        var today = days.FindIndex(day => day.IsCurrent);
        if (today >= 0)
        {
            var angle = today * 2f * MathF.PI / days.Count;
            BloomPetals.DrawMoment(canvas, centerX + ringRadius * MathF.Sin(angle), centerY - ringRadius * MathF.Cos(angle),
                currentRadius, currentRadius * 2.4f, _petals, tokens.Accent);
        }

        for (var index = 0; index < days.Count; index++)
        {
            var day = days[index];
            if (!day.IsCurrent)
            {
                canvas.FillColor = AppThemeResources.GetCyclePhaseColor(day.Phase);
                DrawDot(canvas, centerX, centerY, ringRadius, index, days.Count, dotRadius);
                continue;
            }

            canvas.FillColor = tokens.Canvas;
            DrawDot(canvas, centerX, centerY, ringRadius, index, days.Count, currentRadius + ringWidth);
            canvas.FillColor = tokens.Accent;
            DrawDot(canvas, centerX, centerY, ringRadius, index, days.Count, currentRadius);
        }
    }

    private static void DrawDot(ICanvas canvas, float centerX, float centerY, float ringRadius, int index, int count,
        float radius)
    {
        var angle = index * 2f * MathF.PI / count;
        var x = centerX + ringRadius * MathF.Sin(angle);
        var y = centerY - ringRadius * MathF.Cos(angle);
        canvas.FillCircle(x, y, radius);
    }
}

/// <summary>B14 phase bar: one rounded segment per phase, sized by its share of the cycle, with a tick on today.
/// Unknown timing shows a neutral track with no tick and no phase colour.</summary>
public sealed class CyclePhaseBarView : GraphicsView, IDrawable
{
    public static readonly BindableProperty DaysProperty = BindableProperty.Create(
        nameof(Days), typeof(IEnumerable<CycleOrbitDay>), typeof(CyclePhaseBarView), null,
        propertyChanged: (view, _, _) => ((CyclePhaseBarView)view).Invalidate());

    public static readonly BindableProperty HasDayProperty = BindableProperty.Create(
        nameof(HasDay), typeof(bool), typeof(CyclePhaseBarView), false,
        propertyChanged: (view, _, _) => ((CyclePhaseBarView)view).Invalidate());

    private readonly ThemeChangeObserver _themeObserver;

    /// <summary>Wires the bar to repaint when its data or the appearance changes.</summary>
    public CyclePhaseBarView()
    {
        Drawable = this;
        InputTransparent = true;
        _themeObserver = new ThemeChangeObserver(_ => Invalidate());
    }

    /// <summary>The cycle days the bar summarises.</summary>
    public IEnumerable<CycleOrbitDay>? Days
    {
        get => (IEnumerable<CycleOrbitDay>?)GetValue(DaysProperty);
        set => SetValue(DaysProperty, value);
    }

    /// <summary>True when the cycle timing is known.</summary>
    public bool HasDay
    {
        get => (bool)GetValue(HasDayProperty);
        set => SetValue(HasDayProperty, value);
    }

    /// <summary>Observes the app theme only while the bar is on screen.</summary>
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        if (Handler is null)
            _themeObserver.Detach();
        else
            _themeObserver.Attach();
    }

    /// <summary>Draws the phase segments and the current-day tick.</summary>
    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        var width = dirtyRect.Width;
        if (width < 20f)
            return;

        var tokens = AppThemeResources.CurrentTokens;
        var barHeight = Math.Min(8f, dirtyRect.Height);
        var barTop = dirtyRect.Y + (dirtyRect.Height - barHeight) / 2f;
        var days = Days?.ToList() ?? [];
        if (!HasDay || days.Count == 0)
        {
            canvas.FillColor = tokens.Hairline;
            canvas.FillRoundedRectangle(dirtyRect.X, barTop, width, barHeight, barHeight / 2f);
            return;
        }

        var gap = 2f;
        var runStart = 0;
        while (runStart < days.Count)
        {
            var runEnd = runStart;
            while (runEnd + 1 < days.Count && days[runEnd + 1].Phase == days[runStart].Phase)
                runEnd++;

            var left = dirtyRect.X + width * runStart / days.Count + gap / 2f;
            var right = dirtyRect.X + width * (runEnd + 1) / days.Count - gap / 2f;
            var segmentWidth = Math.Max(2f, right - left);
            canvas.FillColor = AppThemeResources.GetCyclePhaseColor(days[runStart].Phase);
            canvas.FillRoundedRectangle(left, barTop, segmentWidth, barHeight, barHeight / 2f);
            runStart = runEnd + 1;
        }

        var currentIndex = days.FindIndex(day => day.IsCurrent);
        if (currentIndex < 0)
            return;

        var tickWidth = 4f;
        var tickHeight = Math.Min(dirtyRect.Height, barHeight + 8f);
        var tickX = dirtyRect.X + width * (currentIndex + 0.5f) / days.Count - tickWidth / 2f;
        var tickY = dirtyRect.Y + (dirtyRect.Height - tickHeight) / 2f;
        canvas.FillColor = tokens.Ink;
        canvas.FillRoundedRectangle(tickX, tickY, tickWidth, tickHeight, tickWidth / 2f);
    }
}
