using System.Globalization;
using Microsoft.Maui.Graphics;
using MuscleCuties.UI.Models.UI.Common;
using MuscleCuties.UI.Services.Exercise;


namespace MuscleCuties.UI.Models.UI.Workout;

/// <summary>One session card in the workout list: what the session is, how long it takes, whether</summary>
/// it is done, and the optional/easier markers the person can set.</summary>
public partial class WorkoutItem : ObservableObject, IWorkoutAgendaSession
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InspectionActionKey))]
    private bool _inspectionOpen;
    [ObservableProperty] private string _inspectionText = string.Empty;
    public string InspectionActionKey => InspectionOpen ? "Workout_Inspection_Close" : "Workout_Inspection_Open";
    internal int InspectionRevision { get; set; }

    /// <summary>Planned day this card opens; zero for a session that is not on the plan.</summary>
    public int WorkoutDayId { get; set; }
    /// <summary>Activity tag, which selects the card's glyph and colours.</summary>
    public string Tag { get; set; } = string.Empty;
    /// <summary>Glyph for the card's activity tag.</summary>
    public string IconGlyph => WorkoutActivityIcons.ForTag(Tag);
    /// <summary>The muscles this session's own exercises work, or null when none is drawn.</summary>
    public TileArt? Picture { get; set; }
    /// <summary>True when the row has its picture; otherwise it is text only.</summary>
    public bool HasPicture => Picture is not null;
    /// <summary>Weekday label shown above the title.</summary>
    public string DayLabel { get; set; } = string.Empty;
    /// <summary>Session name shown as the card title.</summary>
    public string Title { get; set; } = string.Empty;
    /// <summary>Estimated length, already formatted with its unit.</summary>
    public string Duration { get; set; } = string.Empty;
    /// <summary>True when the session has a length to show in its agenda row.</summary>
    public bool HasDuration => !string.IsNullOrWhiteSpace(Duration);
    /// <summary>Movements in the session, used for the summary line.</summary>
    public int ExerciseCount { get; set; }
    /// <summary>Activity blocks in the session, used when the session has no exercise rows.</summary>
    public int ActivityCount { get; set; }
    /// <summary>Secondary line combining the counts and focus of the session.</summary>
    public string DetailsText { get; set; } = string.Empty;
    /// <summary>True when the session has a secondary line to show in its agenda row.</summary>
    public bool HasDetails => !string.IsNullOrWhiteSpace(DetailsText);
    /// <summary>The weekday a finished session was really done; empty while it is open or the day is unknown.</summary>
    public string CompletedDayLabel { get; set; } = string.Empty;
    /// <summary>How long a finished session really took: empty until it is read, null while the plan's length stands.</summary>
    public string? RecordedDuration { get; set; }
    private string RowDuration => RecordedDuration ?? UiTextCatalog.TranslateRuntimeText(Duration);
    /// <summary>True when a rule separates this week row from the one above it.</summary>
    public bool ShowTrainDivider { get; set; }
    /// <summary>The exercises that set this session apart from another one with the same name this week, read out with the
    /// row; empty when its name does.</summary>
    public string DistinctFocus { get; set; } = string.Empty;
    /// <summary>True when the session is planned for today or was done today.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TrainDay), nameof(IsCurrent))]
    private bool _isToday;
    /// <summary>True for the session that is started and not finished.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TrainSubtitle), nameof(IsCurrent))]
    private bool _isInProgress;
    /// <summary>True for the one row the week points at: the session in progress, or today's while it is open.</summary>
    public bool IsCurrent => IsInProgress || IsToday && !IsCompleted;
    /// <summary>The week row's first line: the day it was done or is planned for.</summary>
    public string TrainDay => IsToday ? UiTextCatalog.Get("Common_Today")
        : DayName(SpokenDay.Length > 0 ? SpokenDay : CompletedDayLabel.Length > 0 ? CompletedDayLabel : DayLabel);
    /// <summary>The week row's title: the session's name.</summary>
    public string TrainTitle => UiTextCatalog.TranslateRuntimeText(Title);
    /// <summary>The week row's one quiet line: in progress or done, and the length.</summary>
    public string TrainSubtitle => string.Join(" · ", new[]
    {
        IsInProgress ? UiTextCatalog.Get("Workout_Ready_InProgress")
            : IsCompleted ? UiTextCatalog.Get("Workout_Bloom_Done") : string.Empty,
        RowDuration
    }.Where(part => !string.IsNullOrWhiteSpace(part)));
    /// <summary>Weekdays come in capitals, in lower case or mixed; the row always reads "Wednesday".</summary>
    private static string DayName(string label)
    {
        var day = UiTextCatalog.TranslateRuntimeText(label);
        return day.Length > 1 ? day[..1].ToUpperInvariant() + day[1..].ToLowerInvariant() : day;
    }
    /// <summary>True when a tap on the week row opens something: the saved record or the session.</summary>
    [ObservableProperty] private bool _opensFromWeek = true;
    /// <summary>Why the week row did not open, after a tap; empty until then.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WeekRowSpokenText))]
    private string _weekRowNote = string.Empty;
    /// <summary>The row's state in words: done, planned, on hold or not available.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WeekRowSpokenText))]
    private string _weekRowState = string.Empty;
    /// <summary>The full weekday the row is read out with.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TrainDay))]
    private string _spokenDay = string.Empty;
    /// <summary>The week row as one spoken line: name, day, length, state, and the reason after a tap that did not open.</summary>
    public string WeekRowSpokenText => string.Join(", ", new[]
    {
        UiTextCatalog.TranslateRuntimeText(Title), DistinctFocus, SpokenDay, RowDuration, WeekRowState, WeekRowNote
    }.Where(part => !string.IsNullOrWhiteSpace(part)));
    /// <summary>Card tint for the session's activity.</summary>
    public Color ActivityBackground { get; set; } = AppThemeResources.GetRequired<Color>("Transparent");
    /// <summary>Text colour that stays readable on the card tint.</summary>
    public Color ActivityTextColor { get; set; } = AppThemeResources.GetRequired<Color>("TextPrimary");
    /// <summary>Rest days keep their card but offer no start action.</summary>
    public bool IsRestDay { get; set; }
    /// <summary>Where the session sits in its week, as shown on the card badge.</summary>
    public string SessionProgressText { get; set; } = "Upcoming";
    /// <summary>Whether the session has been finished, which switches the card to its completed state.</summary>
    public bool IsCompleted { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EasierAlternativeStatusText))]
    private bool _isEasierAlternative;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OptionalStatusText), nameof(CanMarkEasierAlternative))]
    private bool _isOptional;
    /// <summary>Resource key naming the session as optional or required (the view localizes it).</summary>
    public string OptionalStatusText => IsOptional ? "Workout_Readiness_OptionalSession" : "Workout_Readiness_RequiredSession";
    /// <summary>Resource key for the easier-alternative marker, phrased as a state or as the action.</summary>
    public string EasierAlternativeStatusText => IsEasierAlternative
        ? "Workout_Readiness_EasierAlternativeMarked"
        : "Workout_Readiness_MarkEasierAlternative";
    /// <summary>True when the day can be marked optional.</summary>
    public bool CanMarkOptional => !IsCompleted && !IsRestDay;
    /// <summary>True when the day can be swapped for an easier option.</summary>
    public bool CanMarkEasierAlternative => CanMarkOptional && IsOptional;
    // Beta 1.0.0 gates rescheduling to 1.1, so the move action never renders for an eligible day.
    /// <summary>False while the current release keeps rescheduling behind its scope gate.</summary>
    public bool CanReschedule =>
        MuscleCuties.Core.Domain.Workout.BetaWorkoutScope.CanOfferReschedule(IsCompleted, IsRestDay);
}

/// <summary>One recorded set shown on the S42 review, S41 save-failed and B35 summary screens.</summary>
public partial class ReviewSetItem : ObservableObject
{
    /// <summary>The exercise the set belongs to, used to update the right saved log.</summary>
    public int WorkoutDayExerciseId { get; init; }
    /// <summary>Zero-based position in the saved observed sets, so an edit replaces the same entry.</summary>
    public int SetIndex { get; init; }
    /// <summary>Set number as the person sees it, starting at one.</summary>
    public int SetNumber { get; init; }
    /// <summary>True when the movement records a load, so the value names kilograms.</summary>
    public bool UsesWeight { get; init; } = true;
    /// <summary>Number the set was recorded with.</summary>
    [ObservableProperty] private double _weightKg;
    /// <summary>Repetitions the set was recorded with.</summary>
    [ObservableProperty] private int _repsCompleted;
    /// <summary>The editable weight text while the set is being corrected.</summary>
    [ObservableProperty] private string _weightInput = string.Empty;
    /// <summary>The editable reps text while the set is being corrected.</summary>
    [ObservableProperty] private string _repsInput = string.Empty;
    /// <summary>Localized set label, e.g. "Set 1".</summary>
    [ObservableProperty] private string _setLabel = string.Empty;
    /// <summary>Formatted recorded value, e.g. "20 kg × 10".</summary>
    [ObservableProperty] private string _valueText = string.Empty;
    /// <summary>True while the set's weight and reps fields are open.</summary>
    [ObservableProperty] private bool _isEditing;
    /// <summary>True while the corrected set is being sent.</summary>
    [ObservableProperty] private bool _isSaving;
    /// <summary>VoiceOver text for the set chip, naming the set and its recorded value.</summary>
    public string AccessibilityText => string.IsNullOrWhiteSpace(SetLabel) ? ValueText : $"{SetLabel} · {ValueText}";
    partial void OnValueTextChanged(string value) => OnPropertyChanged(nameof(AccessibilityText));
    partial void OnSetLabelChanged(string value) => OnPropertyChanged(nameof(AccessibilityText));
}

/// <summary>One known number of a finished workout with its caption. A number nobody recorded gets no metric, so it gets no tile.</summary>
public sealed record WorkoutMetric(string Value, string Label)
{
    /// <summary>The tile as one phrase for the screen reader.</summary>
    public string AccessibilityText => $"{Label}: {Value}";

    /// <summary>The time a workout took, or null when it was not recorded.</summary>
    public static WorkoutMetric? Duration(int seconds) => seconds <= 0 ? null
        : new(DisplayFormat.CompletedWorkoutDuration(seconds), UiTextCatalog.Get("Workout_History_DurationHeader"));

    /// <summary>The effort she rated, or null when she did not rate it.</summary>
    public static WorkoutMetric? Effort(int? rating) => rating is not { } effort ? null
        : new(UiTextCatalog.Format("Workout_Session_SummaryEffortFormat", effort),
            UiTextCatalog.Get("Workout_Session_SummaryEffortHeader"));
}

/// <summary>One exercise with its recorded sets, shared by the review, save-failed and saved summary screens.</summary>
public partial class ReviewExerciseItem : ObservableObject
{
    /// <summary>Workout-day exercise identity, so edits address the right saved log.</summary>
    public int WorkoutDayExerciseId { get; init; }
    /// <summary>Catalog identity of the exercise, which its picture belongs to.</summary>
    public int ExerciseId { get; init; }
    /// <summary>The muscle map tile, the same picture every other exercise list shows.</summary>
    public TileArt Picture => ExerciseTileArt.ForExercise(ExerciseId);
    /// <summary>Localized exercise name.</summary>
    public string Name { get; init; } = string.Empty;
    /// <summary>True when the movement records a load.</summary>
    public bool UsesWeight { get; init; } = true;
    /// <summary>Recorded sets in set order.</summary>
    public ObservableCollection<ReviewSetItem> Sets { get; } = [];
    /// <summary>Set values joined for the saved summary row, e.g. "20 kg × 10 · 20 kg × 10".</summary>
    [ObservableProperty] private string _setsJoinedText = string.Empty;
    /// <summary>The set whose editor is open in this exercise, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEditingSet))]
    private ReviewSetItem? _editingSet;
    /// <summary>True when one set of this exercise is being corrected.</summary>
    public bool HasEditingSet => EditingSet is not null;
    /// <summary>True when the exercise has at least one recorded set.</summary>
    public bool HasSets => Sets.Count > 0;
}

/// <summary>One pain-location choice on the B34 report-pain screen.</summary>
public partial class PainLocationOption : ObservableObject
{
    /// <summary>Stable key of the location (Knee, Hip, Back, Other).</summary>
    public string Key { get; init; } = string.Empty;
    /// <summary>Localized label shown on the chip.</summary>
    public string Label { get; init; } = string.Empty;
    [ObservableProperty] private bool _isSelected;
    /// <summary>VoiceOver text for the chip, naming the state in the active language.</summary>
    public string AccessibilityText => IsSelected
        ? $"{Label} · {MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Common_Selected")}"
        : Label;
    partial void OnIsSelectedChanged(bool value) => OnPropertyChanged(nameof(AccessibilityText));
}

/// <summary>Header of an activity block in the list: its tag, title, movement count and colours.</summary>
public sealed record WorkoutActivitySection(
    string Tag,
    string Title,
    int ExerciseCount,
    Color Background,
    Color TextColor)
{
    /// <summary>Movement count in the language's plural form, from the same catalog family the card uses.</summary>
    public string ExerciseCountText =>
        UiTextCatalog.FormatPlural("Workout_Featured_ExercisesCount", ExerciseCount);
}

/// <summary>One selectable date in the reschedule sheet.</summary>
public partial class RescheduleDateOption : ObservableObject
{
    /// <summary>The date of the entry.</summary>
    public DateOnly Date { get; }
    /// <summary>The day label shown in the list.</summary>
    public string DayLabel { get; }
    /// <summary>The date formatted for display.</summary>
    public string FormattedDate { get; }
    [ObservableProperty] private bool _isSelected;

    /// <summary>Builds an option from the date and the two label forms the row shows.</summary>
    public RescheduleDateOption(DateOnly date, string dayLabel, string formattedDate)
    {
        Date = date;
        DayLabel = dayLabel;
        FormattedDate = formattedDate;
    }

    /// <summary>Weekday and date on one line, which is what the sheet row shows.</summary>
    public string DisplayText => $"{DayLabel}, {FormattedDate}";

    /// <summary>The weekday in its short form, for one column of the week grid.</summary>
    public string ShortDayText => Date.ToString("ddd", CultureInfo.CurrentCulture);

    /// <summary>The day of the month shown in the week grid.</summary>
    public string DayNumberText => Date.Day.ToString(CultureInfo.CurrentCulture);

    /// <summary>Short weekday and day number, as the From and To card and the move button name a date.</summary>
    public string SummaryText => $"{ShortDayText} {DayNumberText}";

    /// <summary>This date's column in the week grid.</summary>
    public int Column { get; init; }

    /// <summary>The one-word state under the day number.</summary>
    public string ChipText { get; init; } = string.Empty;

    /// <summary>True on the date the workout is scheduled for now.</summary>
    public bool IsCurrent { get; init; }

    /// <summary>The spoken form: the full date and the full reason.</summary>
    public string AccessibilityText => HasStatusText ? $"{DisplayText.TrimEnd('.')}. {StatusText}" : DisplayText;

    /// <summary>False when the date is labelled but cannot take the workout.</summary>
    public bool IsAvailable { get; init; } = true;

    /// <summary>True when the date can take the workout but leaves little time to recover.</summary>
    public bool IsWarning { get; init; }

    /// <summary>Why the date can or cannot take the workout; empty for the legacy sheet.</summary>
    public string StatusText { get; init; } = string.Empty;

    /// <summary>True when a status label is shown under the date.</summary>
    public bool HasStatusText => !string.IsNullOrWhiteSpace(StatusText);
}
