using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>
///     The check every log ends with. It draws itself once the entry is saved and folds back, faster, when it is taken
///     out. As a button face it is a ring with a plus: the plus folds to a dot at the tap, and the disc and the check wait
///     for the save. With petals it opens as a small flower, for the end of an exercise or a workout.
/// </summary>
public sealed class LogMark : GraphicsView, IDrawable
{
    private const string AnimationName = "LogMark";
    private const double Waiting = 0.3;
    private const float DiscFull = 0.75f;
    // The app's check, "M5 12L10 17L19 7", in its 24 point box.
    private static readonly PointF[] Check = [new(5f, 12f), new(10f, 17f), new(19f, 7f)];

    public static readonly BindableProperty IsOnProperty = BindableProperty.Create(
        nameof(IsOn), typeof(bool), typeof(LogMark), false, propertyChanged: OnStateChanged);

    public static readonly BindableProperty IsWaitingProperty = BindableProperty.Create(
        nameof(IsWaiting), typeof(bool), typeof(LogMark), false, propertyChanged: OnStateChanged);

    public static readonly BindableProperty NoteProperty = BindableProperty.Create(
        nameof(Note), typeof(string), typeof(LogMark), null,
        propertyChanged: (view, _, value) => ((LogMark)view).AnswerNote(value as string));

    public static readonly BindableProperty RowKeyProperty = BindableProperty.Create(
        nameof(RowKey), typeof(string), typeof(LogMark), null);

    public static readonly BindableProperty HasDiscProperty = BindableProperty.Create(
        nameof(HasDisc), typeof(bool), typeof(LogMark), false, propertyChanged: OnLookChanged);

    public static readonly BindableProperty HasPetalsProperty = BindableProperty.Create(
        nameof(HasPetals), typeof(bool), typeof(LogMark), false, propertyChanged: OnLookChanged);

    private readonly ThemeChangeObserver _themeObserver;
    private object? _row;
    private string? _rowKey;
    private double _shown;

    /// <summary>The mark is decoration: the row or note beside it says what happened.</summary>
    public LogMark()
    {
        Drawable = this;
        InputTransparent = true;
        AutomationProperties.SetIsInAccessibleTree(this, false);
        _themeObserver = new ThemeChangeObserver(_ => Invalidate());
    }

    /// <summary>True once the entry is saved.</summary>
    public bool IsOn
    {
        get => (bool)GetValue(IsOnProperty);
        set => SetValue(IsOnProperty, value);
    }

    /// <summary>True from the tap until the save has an answer.</summary>
    public bool IsWaiting
    {
        get => (bool)GetValue(IsWaitingProperty);
        set => SetValue(IsWaitingProperty, value);
    }

    /// <summary>The confirmation the mark stands beside; each new one draws the check again.</summary>
    public string? Note
    {
        get => (string?)GetValue(NoteProperty);
        set => SetValue(NoteProperty, value);
    }

    /// <summary>Names the entry when a list replaces the row's item on every change, so the same entry still animates.</summary>
    public string? RowKey
    {
        get => (string?)GetValue(RowKeyProperty);
        set => SetValue(RowKeyProperty, value);
    }

    /// <summary>Draws the ring with a plus that becomes a filled disc with a check.</summary>
    public bool HasDisc
    {
        get => (bool)GetValue(HasDiscProperty);
        set => SetValue(HasDiscProperty, value);
    }

    /// <summary>Opens petals behind the check.</summary>
    public bool HasPetals
    {
        get => (bool)GetValue(HasPetalsProperty);
        set => SetValue(HasPetalsProperty, value);
    }

    /// <summary>Draws the mark again from nothing.</summary>
    public void Replay()
    {
        Show(0);
        Move(1);
    }

    /// <summary>Draws the mark at the point it has reached.</summary>
    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        var size = Math.Min(dirtyRect.Width, dirtyRect.Height);
        if (size < 4f)
            return;

        var tokens = AppThemeResources.CurrentTokens;
        var center = dirtyRect.Center;
        var shown = (float)_shown;
        canvas.StrokeLineCap = LineCap.Round;
        canvas.StrokeLineJoin = LineJoin.Round;
        canvas.StrokeSize = 2f;

        if (HasDisc)
        {
            var radius = size / 2f - 1f;
            canvas.StrokeColor = tokens.Accent;
            canvas.DrawCircle(center, radius);
            var folded = Math.Clamp(shown / (float)Waiting, 0f, 1f);
            var arm = size * 0.22f * (1f - folded);
            if (arm > 0.5f)
            {
                canvas.DrawLine(center.X - arm, center.Y, center.X + arm, center.Y);
                canvas.DrawLine(center.X, center.Y - arm, center.X, center.Y + arm);
            }

            var filled = Math.Clamp((shown - (float)Waiting) / (DiscFull - (float)Waiting), 0f, 1f);
            canvas.FillColor = tokens.Accent;
            if (folded > 0f)
                canvas.FillCircle(center, radius * (0.16f * folded + 0.84f * filled));
            canvas.StrokeColor = tokens.OnAccent;
            DrawCheck(canvas, center, size * 0.5f, (shown - 0.55f) / 0.45f);
            return;
        }

        if (HasPetals)
            BloomPetals.Draw(canvas, center.X, center.Y, 0f, size / 2f, Math.Clamp(shown / DiscFull, 0f, 1f), tokens.Petal);
        canvas.StrokeColor = tokens.Accent;
        DrawCheck(canvas, center, HasPetals ? size * 0.5f : size, HasPetals ? (shown - 0.35f) / 0.65f : shown);
    }

    /// <summary>Observes the app theme only while the mark is on screen.</summary>
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        if (Handler is null)
            _themeObserver.Detach();
        else
            _themeObserver.Attach();
    }

    /// <summary>Lists reuse their rows. A row that now shows another entry takes its state at once; only a change of the
    /// same entry is animated.</summary>
    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        var isSameEntry = RowKey is { } key && key == _rowKey;
        _row = BindingContext;
        _rowKey = RowKey;
        if (Note is not null)
            return;
        if (isSameEntry)
        {
            Move(Target);
            return;
        }

        this.AbortAnimation(AnimationName);
        Show(Target);
    }

    private double Target => IsOn ? 1 : IsWaiting ? Waiting : 0;

    private static void OnStateChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var mark = (LogMark)bindable;
        // While the row changes hands its bindings arrive one by one; OnBindingContextChanged settles them together.
        if (ReferenceEquals(mark.BindingContext, mark._row))
            mark.Move(mark.Target);
    }

    private static void OnLookChanged(BindableObject bindable, object oldValue, object newValue) => ((LogMark)bindable).Invalidate();

    private void AnswerNote(string? note)
    {
        if (string.IsNullOrEmpty(note))
        {
            this.AbortAnimation(AnimationName);
            Show(0);
            return;
        }

        Replay();
    }

    private void Move(double target)
    {
        if (Math.Abs(target - _shown) < 0.001)
        {
            this.AbortAnimation(AnimationName);
            return;
        }

        var length = target < _shown || target < 1 ? LogMotion.UndoMilliseconds
            : HasPetals ? LogMotion.OpenMilliseconds : LogMotion.DrawMilliseconds;
        LogMotion.Run(this, AnimationName, _shown, target, length, Show);
    }

    private void Show(double value)
    {
        _shown = value;
        Invalidate();
    }

    /// <summary>Draws the first part of the check, both strokes at one speed.</summary>
    private static void DrawCheck(ICanvas canvas, PointF center, float size, float part)
    {
        if (part <= 0f)
            return;

        var scale = size / 24f;
        PointF At(PointF point) => new(center.X + (point.X - 12f) * scale, center.Y + (point.Y - 12f) * scale);
        var first = Check[0].Distance(Check[1]);
        var left = Math.Min(part, 1f) * (first + Check[1].Distance(Check[2]));
        var path = new PathF();
        path.MoveTo(At(Check[0]));
        path.LineTo(At(Along(Check[0], Check[1], left / first)));
        if (left > first)
            path.LineTo(At(Along(Check[1], Check[2], (left - first) / Check[1].Distance(Check[2]))));
        canvas.DrawPath(path);
    }

    private static PointF Along(PointF from, PointF to, float part)
    {
        part = Math.Clamp(part, 0f, 1f);
        return new PointF(from.X + (to.X - from.X) * part, from.Y + (to.Y - from.Y) * part);
    }
}
