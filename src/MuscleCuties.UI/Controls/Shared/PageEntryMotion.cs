using System.Runtime.CompilerServices;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>
///     The one shared entrance for a page: a short lift that settles the surface into place.
///     It runs once per view instance, never when Reduce Motion is on, and leaves the view at its
///     resting values even if the platform cancels the animation.
/// </summary>
internal static class PageEntryMotion
{
    private const string AnimationName = "PageEntry";
    private const string CompanionAnimationName = "PageEntryCompanion";
    private static readonly ConditionalWeakTable<VisualElement, EntryState> States = new();

    internal static async Task PlayAsync(VisualElement? target)
    {
        if (target is null)
            return;

        var state = States.GetValue(target, _ => new EntryState());
        if (state.EntryPlayed)
        {
            Settle(target);
            return;
        }

        state.EntryPlayed = true;
        if (MotionSettings.ReduceMotion)
        {
            Settle(target);
            return;
        }

        target.AbortAnimation(AnimationName);
        // 8 pt of lift: enough to settle the surface, small enough that the header does not
        // visibly travel on every first tab visit. The page is readable from its first frame: a page that
        // started transparent stayed blank for as long as other work held the animation back.
        target.TranslationY = AppThemeResources.GetDouble("UiSpaceTight");

        try
        {
            await target.TranslateToAsync(
                AppThemeResources.GetDouble("UiMotionOffsetZero"),
                AppThemeResources.GetDouble("UiMotionOffsetZero"),
                (uint)AppThemeResources.GetDouble("UiMotionDuration160"),
                Easing.CubicOut);
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[PageEntryMotion] Entrance animation stopped early ({exception.GetType().Name}).");
        }
        finally
        {
            Settle(target);
        }
    }

    /// <summary>One secondary companion reveal when the page entrance does not own it. It never replays.</summary>
    internal static async Task PlayCompanionAsync(VisualElement? target)
    {
        if (target is null)
            return;

        var state = States.GetValue(target, _ => new EntryState());
        if (state.CompanionPlayed)
        {
            Settle(target);
            return;
        }

        state.CompanionPlayed = true;
        if (MotionSettings.ReduceMotion)
        {
            Settle(target);
            return;
        }

        target.AbortAnimation(CompanionAnimationName);
        target.TranslationY = AppThemeResources.GetDouble("UiSpaceMicro");
        try
        {
            await target.TranslateToAsync(
                AppThemeResources.GetDouble("UiMotionOffsetZero"),
                AppThemeResources.GetDouble("UiMotionOffsetZero"),
                (uint)AppThemeResources.GetDouble("UiMotionDuration240"),
                Easing.CubicOut);
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[PageEntryMotion] Companion animation stopped early ({exception.GetType().Name}).");
        }
        finally
        {
            Settle(target);
        }
    }

    /// <summary>Fades in figures that have just arrived. They keep their place, so nothing on the page moves.</summary>
    internal static async Task FadeInAsync(VisualElement target)
    {
        target.CancelAnimations();
        if (MotionSettings.ReduceMotion)
        {
            Settle(target);
            return;
        }

        target.Opacity = AppThemeResources.GetDouble("UiOpacityHidden");
        try
        {
            await target.FadeToAsync(AppThemeResources.GetDouble("UiOpacityFull"),
                (uint)AppThemeResources.GetDouble("UiMotionDuration220"), Easing.CubicOut);
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[PageEntryMotion] Figures stopped fading early ({exception.GetType().Name}).");
        }
        finally
        {
            Settle(target);
        }
    }

    private static void Settle(VisualElement target)
    {
        target.Opacity = AppThemeResources.GetDouble("UiOpacityFull");
        target.TranslationY = AppThemeResources.GetDouble("UiMotionOffsetZero");
    }

    private sealed class EntryState
    {
        public bool EntryPlayed { get; set; }
        public bool CompanionPlayed { get; set; }
    }
}
