namespace MuscleCuties.UI.Controls.Exercise;

/// <summary>
/// One exercise's own muted loop while it is visible on screen. The native iOS handler draws the
/// loop in an AVPlayerLayer with the matching poster underneath; it plays only one loop at a time,
/// pauses off screen and in the background, and keeps the poster under Reduce Motion or when the
/// loop cannot load. Text and layout never wait for the loop.
/// </summary>
public sealed class ExerciseLoopView : View
{
    /// <summary>The bundled loop file name in Resources/Raw, for example exercise_back_squat_day_loop.mp4.</summary>
    public static readonly BindableProperty LoopFileProperty = BindableProperty.Create(
        nameof(LoopFile), typeof(string), typeof(ExerciseLoopView), string.Empty);

    /// <summary>The bundled poster file name in Resources/Raw, for example exercise_back_squat_day_poster.png.</summary>
    public static readonly BindableProperty PosterFileProperty = BindableProperty.Create(
        nameof(PosterFile), typeof(string), typeof(ExerciseLoopView), string.Empty);

    /// <summary>A loop to load ahead because it is likely to be shown next; empty when there is none.</summary>
    public static readonly BindableProperty NextLoopFileProperty = BindableProperty.Create(
        nameof(NextLoopFile), typeof(string), typeof(ExerciseLoopView), string.Empty);

    /// <summary>True while the host surface is the one on screen; false when covered or inactive.</summary>
    public static readonly BindableProperty IsRequestedProperty = BindableProperty.Create(
        nameof(IsRequested), typeof(bool), typeof(ExerciseLoopView), true);

    public string LoopFile
    {
        get => (string)(GetValue(LoopFileProperty) ?? string.Empty);
        set => SetValue(LoopFileProperty, value);
    }

    public string PosterFile
    {
        get => (string)(GetValue(PosterFileProperty) ?? string.Empty);
        set => SetValue(PosterFileProperty, value);
    }

    public string NextLoopFile
    {
        get => (string)(GetValue(NextLoopFileProperty) ?? string.Empty);
        set => SetValue(NextLoopFileProperty, value);
    }

    public bool IsRequested
    {
        get => (bool)GetValue(IsRequestedProperty);
        set => SetValue(IsRequestedProperty, value);
    }
}
