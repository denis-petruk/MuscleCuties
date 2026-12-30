using System.Windows.Input;
using MauiIcons.Core;
using MauiIcons.Fluent;
using MuscleCuties.UI.Models.UI.Workout;

namespace MuscleCuties.UI.Controls.Workout;

/// <summary>
///     Featured workout card on the Train tab, including its rest-day guidance.
/// </summary>
public partial class FeaturedWorkoutCard : ContentView
{
    private const int SingleActivityCount = 1;
    private const int FirstActivityIndex = 0;
    private const int SecondActivityIndex = 1;
    public static readonly BindableProperty BadgeTextProperty =
        BindableProperty.Create(nameof(BadgeText), typeof(string), typeof(FeaturedWorkoutCard), string.Empty);

    public static readonly BindableProperty WorkoutTitleProperty =
        BindableProperty.Create(nameof(WorkoutTitle), typeof(string), typeof(FeaturedWorkoutCard), string.Empty);

    public static readonly BindableProperty SubtitleProperty =
        BindableProperty.Create(nameof(Subtitle), typeof(string), typeof(FeaturedWorkoutCard), string.Empty);

    public static readonly BindableProperty DurationTextProperty =
        BindableProperty.Create(nameof(DurationText), typeof(string), typeof(FeaturedWorkoutCard), string.Empty);

    public static readonly BindableProperty ExercisesCountProperty =
        BindableProperty.Create(nameof(ExercisesCount), typeof(string), typeof(FeaturedWorkoutCard), string.Empty);

    public static readonly BindableProperty IntensityProperty =
        BindableProperty.Create(nameof(Intensity), typeof(string), typeof(FeaturedWorkoutCard), string.Empty);

    public static readonly BindableProperty ActionTextProperty =
        BindableProperty.Create(nameof(ActionText), typeof(string), typeof(FeaturedWorkoutCard), "Start workout");

    public static readonly BindableProperty IsActionVisibleProperty =
        BindableProperty.Create(nameof(IsActionVisible), typeof(bool), typeof(FeaturedWorkoutCard), false);

    public static readonly BindableProperty IsEditActionProperty =
        BindableProperty.Create(nameof(IsEditAction), typeof(bool), typeof(FeaturedWorkoutCard), false);

    public static readonly BindableProperty IsRestDayProperty =
        BindableProperty.Create(nameof(IsRestDay), typeof(bool), typeof(FeaturedWorkoutCard), false);

    public static readonly BindableProperty AccentColorProperty =
        BindableProperty.Create(nameof(AccentColor), typeof(Color), typeof(FeaturedWorkoutCard),
            default);

    public static readonly BindableProperty AccentTextColorProperty =
        BindableProperty.Create(nameof(AccentTextColor), typeof(Color), typeof(FeaturedWorkoutCard),
            default);

    public static readonly BindableProperty StartCommandProperty =
        BindableProperty.Create(nameof(StartCommand), typeof(ICommand), typeof(FeaturedWorkoutCard));

    public static readonly BindableProperty ActivitySectionsProperty =
        BindableProperty.Create(nameof(ActivitySections), typeof(ObservableCollection<WorkoutActivitySection>),
            typeof(FeaturedWorkoutCard), null, propertyChanged: OnActivitySectionsChanged);

    public static readonly BindableProperty HasMultipleActivitiesProperty =
        BindableProperty.Create(nameof(HasMultipleActivities), typeof(bool), typeof(FeaturedWorkoutCard), false);

    public static readonly BindableProperty ExercisePreviewsProperty =
        BindableProperty.Create(nameof(ExercisePreviews), typeof(ObservableCollection<ExercisePreviewItem>),
            typeof(FeaturedWorkoutCard), null, propertyChanged: OnExercisePreviewsChanged);

    public static readonly BindableProperty IsPreviewExpandedProperty =
        BindableProperty.Create(nameof(IsPreviewExpanded), typeof(bool), typeof(FeaturedWorkoutCard), false,
            propertyChanged: OnIsPreviewExpandedChanged);

    public static readonly BindableProperty TogglePreviewCommandProperty =
        BindableProperty.Create(nameof(TogglePreviewCommand), typeof(ICommand), typeof(FeaturedWorkoutCard));

    /// <summary>Initializes the card declared in its XAML.</summary>
    public FeaturedWorkoutCard()
    {
        InitializeComponent();
        this.SetDynamicResource(AccentColorProperty, "AdaptiveCanvas");
        this.SetDynamicResource(AccentTextColorProperty, "AdaptiveAction");
        TogglePreviewCommand = new Command(() => IsPreviewExpanded = !IsPreviewExpanded);
    }

    public string BadgeText
    {
        get => (string)GetValue(BadgeTextProperty);
        set => SetValue(BadgeTextProperty, value);
    }

    public string WorkoutTitle
    {
        get => (string)GetValue(WorkoutTitleProperty);
        set => SetValue(WorkoutTitleProperty, value);
    }

    public string Subtitle
    {
        get => (string)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public string DurationText
    {
        get => (string)GetValue(DurationTextProperty);
        set => SetValue(DurationTextProperty, value);
    }

    public string ExercisesCount
    {
        get => (string)GetValue(ExercisesCountProperty);
        set => SetValue(ExercisesCountProperty, value);
    }

    public string Intensity
    {
        get => (string)GetValue(IntensityProperty);
        set => SetValue(IntensityProperty, value);
    }

    public string ActionText
    {
        get => (string)GetValue(ActionTextProperty);
        set => SetValue(ActionTextProperty, value);
    }

    public bool IsActionVisible
    {
        get => (bool)GetValue(IsActionVisibleProperty);
        set => SetValue(IsActionVisibleProperty, value);
    }

    public bool IsEditAction
    {
        get => (bool)GetValue(IsEditActionProperty);
        set => SetValue(IsEditActionProperty, value);
    }

    public bool IsRestDay
    {
        get => (bool)GetValue(IsRestDayProperty);
        set => SetValue(IsRestDayProperty, value);
    }

    public Color AccentColor
    {
        get => (Color)GetValue(AccentColorProperty);
        set => SetValue(AccentColorProperty, value);
    }

    public Color AccentTextColor
    {
        get => (Color)GetValue(AccentTextColorProperty);
        set => SetValue(AccentTextColorProperty, value);
    }

    public ICommand? StartCommand
    {
        get => (ICommand?)GetValue(StartCommandProperty);
        set => SetValue(StartCommandProperty, value);
    }

    public ObservableCollection<WorkoutActivitySection>? ActivitySections
    {
        get => (ObservableCollection<WorkoutActivitySection>?)GetValue(ActivitySectionsProperty);
        set => SetValue(ActivitySectionsProperty, value);
    }

    public bool HasMultipleActivities
    {
        get => (bool)GetValue(HasMultipleActivitiesProperty);
        set => SetValue(HasMultipleActivitiesProperty, value);
    }

    /// <summary>True when the workout has activity sections.</summary>
    public bool HasActivities => ActivitySections is { Count: > 0 };
    /// <summary>True when the workout has exactly one activity.</summary>
    public bool HasSingleActivity => ActivitySections?.Count == SingleActivityCount;

    public ObservableCollection<ExercisePreviewItem>? ExercisePreviews
    {
        get => (ObservableCollection<ExercisePreviewItem>?)GetValue(ExercisePreviewsProperty);
        set => SetValue(ExercisePreviewsProperty, value);
    }

    public bool IsPreviewExpanded
    {
        get => (bool)GetValue(IsPreviewExpandedProperty);
        set => SetValue(IsPreviewExpandedProperty, value);
    }

    public ICommand? TogglePreviewCommand
    {
        get => (ICommand?)GetValue(TogglePreviewCommandProperty);
        set => SetValue(TogglePreviewCommandProperty, value);
    }

    /// <summary>True when the card has exercise previews to show.</summary>
    public bool HasExercisePreviews => ExercisePreviews is { Count: > 0 };

    /// <summary>How many exercises the preview holds, in the language's plural form, and empty when the plan has
    /// none.</summary>
    public string ExercisePreviewsCountText => ExercisePreviews is { Count: > 0 } previews
        ? $"({UiTextCatalog.FormatPlural("Workout_Featured_ExercisesCount", previews.Count)})"
        : string.Empty;

    /// <summary>The preview toggle names what tapping it will do, not the state it is in.</summary>
    public string PreviewChevron => IsPreviewExpanded
        ? UiTextCatalog.Get("Workout_Featured_PreviewCollapse")
        : UiTextCatalog.Get("Workout_Featured_PreviewExpand");

    /// <summary>The action's icon: a history clock when the card opens a completed session, a play when it starts the session, tinted and sized</summary>
    /// from the theme.</summary>
    public ImageSource ActionIcon => (IsEditAction ? FluentIcons.History24 : FluentIcons.Play24)
        .ToImageSource(AppThemeResources.GetColor("IconContrastDark"), AppThemeResources.GetDouble("UiDimension15"));

    /// <summary>The first activity the session is built from.</summary>
    public string PrimaryActivityTitle { get; private set; } = string.Empty;
    /// <summary>How much of that first activity the session contains.</summary>
    public string PrimaryActivityCount { get; private set; } = string.Empty;
    /// <summary>The first activity's accent fill, taken from its own colour so the chip matches the rest of the app.</summary>
    public Color PrimaryActivityBackground { get; private set; } = AppThemeResources.GetRequired<Color>("Transparent");
    /// <summary>The ink that stays readable on that fill.</summary>
    public Color PrimaryActivityTextColor { get; private set; } = AppThemeResources.GetRequired<Color>("TextPrimary");

    /// <summary>The second activity, empty when the session has only one.</summary>
    public string SecondaryActivityTitle { get; private set; } = string.Empty;
    /// <summary>How much of the second activity the session contains.</summary>
    public string SecondaryActivityCount { get; private set; } = string.Empty;
    /// <summary>The second activity's accent fill.</summary>
    public Color SecondaryActivityBackground { get; private set; } = AppThemeResources.GetRequired<Color>("Transparent");
    /// <summary>The ink for the second chip's fill.</summary>
    public Color SecondaryActivityTextColor { get; private set; } = AppThemeResources.GetRequired<Color>("TextPrimary");

    /// <summary>Refreshes the card's derived flags when the previews change.</summary>
    private static void OnExercisePreviewsChanged(BindableObject bindable, object oldValue, object newValue)
    {
        if (bindable is FeaturedWorkoutCard card)
        {
            card.OnPropertyChanged(nameof(HasExercisePreviews));
            card.OnPropertyChanged(nameof(ExercisePreviewsCountText));
        }
    }

    /// <summary>Refreshes the card when the preview expansion changes.</summary>
    private static void OnIsPreviewExpandedChanged(BindableObject bindable, object oldValue, object newValue)
    {
        if (bindable is FeaturedWorkoutCard card) card.OnPropertyChanged(nameof(PreviewChevron));
    }

    /// <summary>Refreshes the card's derived flags when the sections change.</summary>
    private static void OnActivitySectionsChanged(BindableObject bindable, object oldValue, object newValue)
    {
        if (bindable is FeaturedWorkoutCard card)
            card.RefreshActivityProperties();
    }

    /// <summary>Refreshes the card's derived flags whenever a bound property changes.</summary>
    protected override void OnPropertyChanged(string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);
        if (propertyName == nameof(HasMultipleActivities))
            OnPropertyChanged(nameof(HasSingleActivity));
        else if (propertyName == nameof(IsEditAction)) OnPropertyChanged(nameof(ActionIcon));
        else if (propertyName is nameof(AccentColor) or nameof(AccentTextColor))
            RefreshActivityProperties();
    }

    /// <summary>Rebuilds both activity chips from the plan, so the card shows what the session really contains rather than what</summary>
    /// was last shown.</summary>
    private void RefreshActivityProperties()
    {
        var sections = ActivitySections;
        if (sections is null || sections.Count == 0)
        {
            PrimaryActivityTitle = string.Empty;
            PrimaryActivityCount = string.Empty;
            PrimaryActivityBackground = AccentColor;
            PrimaryActivityTextColor = AccentTextColor;
        }
        else
        {
            var primary = sections[FirstActivityIndex];
            PrimaryActivityTitle = ShortActivityTitle(primary);
            PrimaryActivityCount = primary.ExerciseCountText;
            PrimaryActivityBackground = primary.Background;
            PrimaryActivityTextColor = primary.TextColor;

            if (sections.Count > SingleActivityCount)
            {
                var secondary = sections[SecondActivityIndex];
                SecondaryActivityTitle = ShortActivityTitle(secondary);
                SecondaryActivityCount = secondary.ExerciseCountText;
                SecondaryActivityBackground = secondary.Background;
                SecondaryActivityTextColor = secondary.TextColor;
            }
        }

        OnPropertyChanged(nameof(PrimaryActivityTitle));
        OnPropertyChanged(nameof(HasActivities));
        OnPropertyChanged(nameof(HasSingleActivity));
        OnPropertyChanged(nameof(PrimaryActivityCount));
        OnPropertyChanged(nameof(PrimaryActivityBackground));
        OnPropertyChanged(nameof(PrimaryActivityTextColor));
        OnPropertyChanged(nameof(SecondaryActivityTitle));
        OnPropertyChanged(nameof(SecondaryActivityCount));
        OnPropertyChanged(nameof(SecondaryActivityBackground));
        OnPropertyChanged(nameof(SecondaryActivityTextColor));
    }

    /// <summary>The short title used for an activity's section.</summary>
    private static string ShortActivityTitle(WorkoutActivitySection section) => section.Tag switch
    {
        "CARDIO" => "Cardio",
        "RECOVERY" => "Recovery",
        "REST" => "Rest",
        "STRENGTH" => "Strength",
        _ => section.Title
    };
}
