using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using MuscleCuties.UI.Controls.Shared;

namespace MuscleCuties.UI.Controls.Nutrition;

/// <summary>The day's water as a drop that fills. The scale is fixed, so the level moves by the logged amount and by
/// nothing else; past the top it stays full and the number beside it goes on.</summary>
public sealed class WaterLevel : GraphicsView, IDrawable
{
    private const string AnimationName = "WaterLevel";
    private const double FullMillilitres = 2000;
    private const float FirstSip = 0.16f;

    public static readonly BindableProperty MillilitresProperty = BindableProperty.Create(
        nameof(Millilitres), typeof(int), typeof(WaterLevel), 0,
        propertyChanged: (view, _, _) => ((WaterLevel)view).Rise());

    public static readonly BindableProperty IsLoggingProperty = BindableProperty.Create(
        nameof(IsLogging), typeof(bool), typeof(WaterLevel), false);

    private readonly ThemeChangeObserver _themeObserver;
    private double _shown;

    /// <summary>The drop is decoration: the amount beside it is the text.</summary>
    public WaterLevel()
    {
        Drawable = this;
        InputTransparent = true;
        AutomationProperties.SetIsInAccessibleTree(this, false);
        _themeObserver = new ThemeChangeObserver(_ => Invalidate());
    }

    /// <summary>The day's total.</summary>
    public int Millilitres
    {
        get => (int)GetValue(MillilitresProperty);
        set => SetValue(MillilitresProperty, value);
    }

    /// <summary>True while a saved change is being shown. A day that is only loaded or switched sets the level at once.</summary>
    public bool IsLogging
    {
        get => (bool)GetValue(IsLoggingProperty);
        set => SetValue(IsLoggingProperty, value);
    }

    /// <summary>Draws the outline and the water up to the level.</summary>
    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        var size = Math.Min(dirtyRect.Width, dirtyRect.Height);
        if (size < 8f)
            return;

        // The app's water drop, "M12 2.5s7 7.5 7 12a7 7 0 1 1-14 0c0-4.5 7-12 7-12z", in its 24 point box.
        var scale = size / 24f;
        var left = dirtyRect.Center.X - size / 2f;
        var top = dirtyRect.Center.Y - size / 2f;
        PointF At(float x, float y) => new(left + x * scale, top + y * scale);
        var drop = new PathF();
        drop.MoveTo(At(12f, 2.5f));
        drop.CurveTo(At(12f, 2.5f), At(19f, 10f), At(19f, 14.5f));
        drop.CurveTo(At(19f, 18.37f), At(15.87f, 21.5f), At(12f, 21.5f));
        drop.CurveTo(At(8.13f, 21.5f), At(5f, 18.37f), At(5f, 14.5f));
        drop.CurveTo(At(5f, 10f), At(12f, 2.5f), At(12f, 2.5f));
        drop.Close();

        var color = AppThemeResources.GetColor("WaterLight", "WaterDark");
        // The foot of the drop is narrow, so the first glass starts higher and stays readable.
        var share = (float)Math.Clamp(_shown / FullMillilitres, 0, 1);
        var level = share * (1f - FirstSip) + FirstSip * Math.Min(1f, share * 8f);
        if (level > 0f)
        {
            canvas.SaveState();
            canvas.ClipPath(drop);
            canvas.FillColor = color;
            var height = 19f * scale * level;
            canvas.FillRectangle(left, top + 21.5f * scale - height, size, height);
            canvas.RestoreState();
        }

        canvas.StrokeColor = color;
        canvas.StrokeSize = 1.5f;
        canvas.StrokeLineJoin = LineJoin.Round;
        canvas.DrawPath(drop);
    }

    /// <summary>Observes the app theme only while the drop is on screen.</summary>
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        if (Handler is null)
            _themeObserver.Detach();
        else
            _themeObserver.Attach();
    }

    private void Rise()
    {
        if (!IsLogging)
        {
            this.AbortAnimation(AnimationName);
            Show(Millilitres);
            return;
        }

        LogMotion.Run(this, AnimationName, _shown, Millilitres,
            Millilitres < _shown ? LogMotion.UndoMilliseconds : LogMotion.OpenMilliseconds, Show);
    }

    private void Show(double millilitres)
    {
        _shown = millilitres;
        Invalidate();
    }
}
