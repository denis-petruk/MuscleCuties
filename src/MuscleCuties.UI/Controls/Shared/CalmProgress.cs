using MuscleCuties.UI.Controls.Dashboard;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>Moves a ring, a bar or a plain strip to its new value in under half a second instead of jumping. The first value of a page
/// that is not on screen yet, and every value with Reduce Motion on, is set at once.</summary>
public static class CalmProgress
{
    private const string AnimationName = "CalmProgress";
    private const uint FrameLength = 16;
    private const uint Duration = 450;
    private const uint UndoDuration = 220;

    /// <summary>The value to show, 0 to 1.</summary>
    public static readonly BindableProperty ValueProperty = BindableProperty.CreateAttached(
        "Value", typeof(double), typeof(CalmProgress), 0d, propertyChanged: OnValueChanged);

    /// <summary>Reads the value.</summary>
    public static double GetValue(BindableObject view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return (double)view.GetValue(ValueProperty);
    }

    /// <summary>Sets the value.</summary>
    public static void SetValue(BindableObject view, double value)
    {
        ArgumentNullException.ThrowIfNull(view);
        view.SetValue(ValueProperty, value);
    }

    private static void OnValueChanged(BindableObject bindable, object oldValue, object newValue)
    {
        if (bindable is not VisualElement view) return;
        var target = (double)newValue;
        view.AbortAnimation(AnimationName);
        var from = Shown(view);
        if (MotionSettings.ReduceMotion)
        {
            Show(view, target);
            return;
        }

        if (!view.IsLoaded || !double.IsFinite(target))
        {
            Show(view, target);
            return;
        }

        view.Animate(AnimationName, value => Show(view, value), from, target, FrameLength,
            target < from ? UndoDuration : Duration, Easing.CubicOut);
    }

    private static double Shown(VisualElement view) => view switch
    {
        DashboardProgressRing ring => ring.Progress,
        ProgressBar bar => bar.Progress,
        BoxView strip => strip.ScaleX,
        _ => 0d
    };

    private static void Show(VisualElement view, double value)
    {
        if (view is DashboardProgressRing ring) ring.Progress = (float)value;
        else if (view is ProgressBar bar) bar.Progress = value;
        else if (view is BoxView strip) strip.ScaleX = value;
    }
}
