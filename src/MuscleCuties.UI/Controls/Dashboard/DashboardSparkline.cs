using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using MuscleCuties.UI.Controls.Shared;
using MuscleCuties.UI.Models.UI.Dashboard;

namespace MuscleCuties.UI.Controls.Dashboard;

/// <summary>
///     Compact trend line drawn for a dashboard metric.
/// </summary>
public sealed class DashboardSparkline : GraphicsView, IDrawable
{
    public static readonly BindableProperty PointsProperty = BindableProperty.Create(
        nameof(Points), typeof(IReadOnlyList<DashboardTrendPoint>), typeof(DashboardSparkline),
        Array.Empty<DashboardTrendPoint>(), propertyChanged: (view, _, _) => ((DashboardSparkline)view).Invalidate());

    public static readonly BindableProperty IsWeightProperty = BindableProperty.Create(
        nameof(IsWeight), typeof(bool), typeof(DashboardSparkline), false,
        propertyChanged: (view, _, _) => ((DashboardSparkline)view).Invalidate());

    private readonly ThemeChangeObserver _themeObserver;

    /// <summary>Wires the sparkline to redraw whenever its points or colours change.</summary>
    public DashboardSparkline()
    {
        Drawable = this;
        HeightRequest = AppThemeResources.GetDouble("UiDimension68");
        InputTransparent = true;
        // The ink and track colours are resolved while drawing, so a theme switch has to repaint the line.
        _themeObserver = new ThemeChangeObserver(_ => Invalidate());
    }

    /// <summary>Observes the app theme only while the sparkline is on screen.</summary>
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        if (Handler is null)
            _themeObserver.Detach();
        else
            _themeObserver.Attach();
    }

    public IReadOnlyList<DashboardTrendPoint> Points
    {
        get => (IReadOnlyList<DashboardTrendPoint>)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public bool IsWeight
    {
        get => (bool)GetValue(IsWeightProperty);
        set => SetValue(IsWeightProperty, value);
    }

    /// <summary>Draws the week's points as one line, and nothing for fewer than two points, where a line would say nothing.</summary>
    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        var points = Points;
        if (points is null || points.Count == 0 ||
            dirtyRect.Width < AppThemeResources.GetDouble("UiDimension20") ||
            dirtyRect.Height < AppThemeResources.GetDouble("UiDimension20"))
            return;

        var values = points.Select(point => IsWeight ? point.WeightKg : point.ReadinessScore).ToArray();
        var present = values.Where(value => value.HasValue && double.IsFinite(value.Value)).Select(value => value!.Value).ToArray();
        if (present.Length == 0)
            return;

        var isDark = Application.Current?.RequestedTheme == AppTheme.Dark;
        var ink = AppThemeResources.GetColor(IsWeight ? "DashboardWeightAccent" : "DashboardReadinessAccent", default);
        canvas.StrokeColor = AppThemeResources.GetColor(isDark ? "DashboardChartTrackDark" : "DashboardChartTrackLight", default);
        var chartInset = (float)AppThemeResources.GetDouble("UiSpaceTight");
        var chartWidthInset = (float)AppThemeResources.GetDouble("UiSpaceControl");
        var chartBottomInset = (float)AppThemeResources.GetDouble("UiDimension18");
        canvas.StrokeSize = (float)AppThemeResources.GetDouble("UiStrokeWidth1");
        canvas.DrawLine(chartInset, dirtyRect.Height - chartInset, dirtyRect.Width - chartInset,
            dirtyRect.Height - chartInset);

        var min = IsWeight ? present.Min() : 0d;
        var max = IsWeight ? present.Max() : 100d;
        var padding = IsWeight ? Math.Max(0.5d, (max - min) * 0.25d) : 0d;
        min -= padding;
        max += padding;
        var range = Math.Max(0.01d, max - min);
        if (!double.IsFinite(range) || range <= 0.0001d)
            return;

        var left = chartInset;
        var width = dirtyRect.Width - chartWidthInset;
        var top = chartInset;
        var height = dirtyRect.Height - chartBottomInset;

        canvas.StrokeColor = ink;
        canvas.StrokeSize = (float)AppThemeResources.GetDouble("UiStrokeWidth2_5");
        var lastPointIndex = Math.Max(values.Length - 1, 1);
        for (var i = 1; i < values.Length; i++)
        {
            if (!values[i - 1].HasValue || !values[i].HasValue ||
                !double.IsFinite(values[i - 1]!.Value) || !double.IsFinite(values[i]!.Value))
                continue;
            canvas.DrawLine(left + width * (i - 1) / lastPointIndex,
                top + height * (float)(1d - (values[i - 1]!.Value - min) / range),
                left + width * i / lastPointIndex,
                top + height * (float)(1d - (values[i]!.Value - min) / range));
        }

        canvas.FillColor = ink;
        for (var i = 0; i < values.Length; i++)
        {
            if (!values[i].HasValue || !double.IsFinite(values[i]!.Value))
                continue;
            var x = left + width * i / lastPointIndex;
            var y = top + height * (float)(1d - (values[i]!.Value - min) / range);
            canvas.FillCircle(x, y, (float)AppThemeResources.GetDouble("UiDimension3_5"));
        }
    }
}
