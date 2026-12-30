using System.Globalization;
using System.Windows.Input;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>Shows the old and new date when the user chooses a day in the themed date picker.</summary>
public sealed class ThemedDateChangedEventArgs(DateTime oldDate, DateTime newDate) : EventArgs
{
    /// <summary>The date before the choice.</summary>
    public DateTime OldDate { get; } = oldDate;

    /// <summary>The date after the choice.</summary>
    public DateTime NewDate { get; } = newDate;
}

/// <summary>An app-styled date field that opens warm day, month and year columns instead of the native iOS calendar.</summary>
public partial class ThemedDatePicker : ContentView
{
    private DatePartsDraft _draft = new();

    public static readonly BindableProperty DateProperty = BindableProperty.Create(
        nameof(Date),
        typeof(DateTime),
        typeof(ThemedDatePicker),
        DateTime.Today,
        BindingMode.TwoWay,
        propertyChanged: OnDateChanged);

    public static readonly BindableProperty MinimumDateProperty = BindableProperty.Create(
        nameof(MinimumDate),
        typeof(DateTime),
        typeof(ThemedDatePicker),
        new DateTime(1900, 1, 1),
        propertyChanged: OnRangeChanged);

    public static readonly BindableProperty MaximumDateProperty = BindableProperty.Create(
        nameof(MaximumDate),
        typeof(DateTime),
        typeof(ThemedDatePicker),
        new DateTime(2100, 12, 31),
        propertyChanged: OnRangeChanged);

    public static readonly BindableProperty DescriptionProperty = BindableProperty.Create(
        nameof(Description),
        typeof(string),
        typeof(ThemedDatePicker),
        string.Empty,
        propertyChanged: OnDescriptionChanged);

    public static readonly BindableProperty PlaceholderProperty = BindableProperty.Create(
        nameof(Placeholder),
        typeof(string),
        typeof(ThemedDatePicker),
        string.Empty,
        propertyChanged: OnAnswerChanged);

    public static readonly BindableProperty IsAnsweredProperty = BindableProperty.Create(
        nameof(IsAnswered),
        typeof(bool),
        typeof(ThemedDatePicker),
        true,
        BindingMode.TwoWay,
        propertyChanged: OnAnswerChanged);

    public static readonly BindableProperty FieldAutomationIdProperty = BindableProperty.Create(
        nameof(FieldAutomationId),
        typeof(string),
        typeof(ThemedDatePicker),
        string.Empty);

    public static readonly BindableProperty IsPlainProperty = BindableProperty.Create(
        nameof(IsPlain),
        typeof(bool),
        typeof(ThemedDatePicker),
        false);

    public static readonly BindableProperty IsOpenProperty = BindableProperty.Create(
        nameof(IsOpen),
        typeof(bool),
        typeof(ThemedDatePicker),
        false,
        propertyChanged: OnIsOpenChanged);

    /// <summary>Raised when the open card is shown.</summary>
    public event EventHandler? Opened;

    /// <summary>Raised when the open card is closed with Done.</summary>
    public event EventHandler? Closed;

    /// <summary>Raised when the user picks a different date.</summary>
    public event EventHandler<ThemedDateChangedEventArgs>? DateSelected;

    /// <summary>Initializes the date picker declared in its XAML.</summary>
    public ThemedDatePicker()
    {
        ToggleCommand = new Command(() =>
        {
            if (IsEnabled)
                IsOpen = !IsOpen;
        });
        DoneCommand = new Command(() => IsOpen = false);
        InitializeComponent();
        VerticalOptions = LayoutOptions.Start;
        DayColumn.Picked += (_, value) => Pick(DatePart.Day, value);
        MonthColumn.Picked += (_, value) => Pick(DatePart.Month, value);
        YearColumn.Picked += (_, value) => Pick(DatePart.Year, value);
    }

    /// <summary>The chosen date, kept in two-way sync with the page.</summary>
    public DateTime Date
    {
        get => (DateTime)GetValue(DateProperty);
        set => SetValue(DateProperty, value);
    }

    /// <summary>The earliest date the user can choose.</summary>
    public DateTime MinimumDate
    {
        get => (DateTime)GetValue(MinimumDateProperty);
        set => SetValue(MinimumDateProperty, value);
    }

    /// <summary>The latest date the user can choose.</summary>
    public DateTime MaximumDate
    {
        get => (DateTime)GetValue(MaximumDateProperty);
        set => SetValue(MaximumDateProperty, value);
    }

    /// <summary>The accessible name of the field.</summary>
    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    /// <summary>The hint shown while no date is chosen.</summary>
    public string Placeholder
    {
        get => (string)GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }

    /// <summary>False while the user has not chosen a date yet: the field shows the placeholder, <see cref="Date"/>
    /// only says where the columns open, and it turns true once day, month and year were all picked.</summary>
    public bool IsAnswered
    {
        get => (bool)GetValue(IsAnsweredProperty);
        set => SetValue(IsAnsweredProperty, value);
    }

    /// <summary>The test hook for the field button.</summary>
    public string FieldAutomationId
    {
        get => (string)GetValue(FieldAutomationIdProperty);
        set => SetValue(FieldAutomationIdProperty, value);
    }

    /// <summary>True inside a ruled list: the field is a plain row like its neighbours, without its own frame.</summary>
    public bool IsPlain
    {
        get => (bool)GetValue(IsPlainProperty);
        set => SetValue(IsPlainProperty, value);
    }

    /// <summary>True while the day, month and year card is open.</summary>
    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    /// <summary>The date as shown in the closed field, with the month in words, or the placeholder.</summary>
    public string DateText => IsAnswered ? DisplayFormat.DateWithFullMonth(Date) : Placeholder;

    /// <summary>The spoken field name with the current date.</summary>
    public string AccessibilityText => string.IsNullOrEmpty(Description) ? DateText : $"{Description}. {DateText}";

    /// <summary>Opens or closes the date card.</summary>
    public ICommand ToggleCommand { get; }

    /// <summary>Closes the date card.</summary>
    public ICommand DoneCommand { get; }

    private DateTime EffectiveMinimum =>
        MinimumDate.Date <= MaximumDate.Date ? MinimumDate.Date : MaximumDate.Date;

    private DateTime EffectiveMaximum =>
        MinimumDate.Date <= MaximumDate.Date ? MaximumDate.Date : MinimumDate.Date;

    private DateTime Clamp(DateTime value)
    {
        var date = value.Date;
        if (date < EffectiveMinimum) return EffectiveMinimum;
        if (date > EffectiveMaximum) return EffectiveMaximum;
        return date;
    }

    private static void OnRangeChanged(BindableObject bindable, object oldValue, object newValue) =>
        ((ThemedDatePicker)bindable).RefreshColumns();

    private static void OnDescriptionChanged(BindableObject bindable, object oldValue, object newValue) =>
        ((ThemedDatePicker)bindable).OnPropertyChanged(nameof(AccessibilityText));

    private static void OnAnswerChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var picker = (ThemedDatePicker)bindable;
        picker.RefreshField();
        picker.RefreshColumns();
    }

    private static void OnDateChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var picker = (ThemedDatePicker)bindable;
        var requested = (DateTime)newValue;
        var clamped = picker.Clamp(requested);
        if (clamped != requested.Date)
        {
            picker.Date = clamped;
            return;
        }

        picker.RefreshField();
        picker.RefreshColumns();
    }

    private static void OnIsOpenChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var picker = (ThemedDatePicker)bindable;
        if (newValue is true)
        {
            // Parts already tapped stay when an unfinished card is opened again.
            if (picker.IsAnswered)
                picker._draft = new DatePartsDraft();
            picker.RefreshColumns();
            picker.CentreColumns();
            picker.Opened?.Invoke(picker, EventArgs.Empty);
            PickerScroll.BringIntoView(picker, () => picker.IsOpen);
            return;
        }

        picker.Closed?.Invoke(picker, EventArgs.Empty);
        PickerScroll.KeepInView(picker);
    }

    private void Pick(DatePart part, int value)
    {
        if (!IsAnswered)
        {
            PickFirstDate(part, value);
            return;
        }

        var date = Clamp(Date);
        var year = part == DatePart.Year ? value : date.Year;
        var month = part == DatePart.Month ? value : date.Month;
        var day = Math.Min(part == DatePart.Day ? value : date.Day, DateTime.DaysInMonth(year, month));
        var chosen = Clamp(new DateTime(year, month, day));
        if (chosen == date)
            return;

        Date = chosen;
        DateSelected?.Invoke(this, new ThemedDateChangedEventArgs(date, chosen));
        CentreColumns();
    }

    /// <summary>Collects the three parts of a first answer; the last one confirms the date and closes the card.</summary>
    private void PickFirstDate(DatePart part, int value)
    {
        _draft.Pick(part, value);
        if (_draft.Date is not { } picked)
        {
            RefreshColumns();
            return;
        }

        var previous = Date;
        Date = Clamp(picked);
        IsAnswered = true;
        DateSelected?.Invoke(this, new ThemedDateChangedEventArgs(previous, Date));
        IsOpen = false;
    }

    private void RefreshField()
    {
        OnPropertyChanged(nameof(DateText));
        OnPropertyChanged(nameof(AccessibilityText));
        FieldLabel.SetDynamicResource(Label.TextColorProperty, IsAnswered ? "AdaptiveInk" : "AdaptiveMuted");
    }

    /// <summary>The columns are filled only while the card is open, so a closed field costs the page nothing.</summary>
    private void RefreshColumns()
    {
        if (!IsOpen)
            return;

        var date = Clamp(Date);
        var culture = CultureInfo.CurrentCulture;
        var days = IsAnswered ? DateTime.DaysInMonth(date.Year, date.Month) : _draft.DaysInMonth;
        var firstYear = EffectiveMinimum.Year;

        DayColumn.Update(Items(1, days, day => day.ToString(culture)), IsAnswered ? date.Day : _draft.Day);
        MonthColumn.Update(Items(1, 12, month => culture.DateTimeFormat.MonthNames[month - 1]),
            IsAnswered ? date.Month : _draft.Month);
        YearColumn.Update(Items(firstYear, EffectiveMaximum.Year - firstYear + 1, year => year.ToString(culture)),
            IsAnswered ? date.Year : _draft.Year);
    }

    private static IReadOnlyList<OptionColumnItem> Items(int first, int count, Func<int, string> label) =>
        [.. Enumerable.Range(first, count).Select(value => new OptionColumnItem(value, label(value)))];

    private void CentreColumns()
    {
        var date = Clamp(Date);
        DayColumn.CentreOn(date.Day);
        MonthColumn.CentreOn(date.Month);
        YearColumn.CentreOn(date.Year);
    }
}
