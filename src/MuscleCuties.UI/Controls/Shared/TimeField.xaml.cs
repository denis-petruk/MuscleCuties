using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Maui.Controls;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>One scrollable value in the time field's open card (an hour or a minute).</summary>
public sealed partial class ThemedTimeOptionItem : ObservableObject
{
    /// <summary>Wraps one numeric value with its two-digit label.</summary>
    public ThemedTimeOptionItem(int value)
    {
        Value = value;
        Label = value.ToString("00", CultureInfo.InvariantCulture);
    }

    /// <summary>The hour or minute number.</summary>
    public int Value { get; }

    /// <summary>The two-digit label shown on the row.</summary>
    public string Label { get; }

    /// <summary>True when this row is the chosen value.</summary>
    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>
/// One time-of-day value slot: a warm input frame that opens hour and minute columns. The value is
/// owned by the caller and never refreshed on a timer, so a sheet opened at 08:58 keeps showing
/// 08:58 while the reader chooses a meal instead of drifting to 08:59 beneath the buttons.
/// </summary>
public partial class TimeField : ContentView
{
    private const double RowHeight = 44;
    private const double ColumnPadding = (220 - RowHeight) / 2;

    public static readonly BindableProperty TimeProperty = BindableProperty.Create(
        nameof(Time),
        typeof(TimeSpan),
        typeof(TimeField),
        TimeSpan.Zero,
        BindingMode.TwoWay,
        propertyChanged: OnTimeChanged);

    public static readonly BindableProperty DescriptionProperty = BindableProperty.Create(
        nameof(Description),
        typeof(string),
        typeof(TimeField),
        string.Empty,
        propertyChanged: OnDescriptionChanged);

    public static readonly BindableProperty HintProperty = BindableProperty.Create(
        nameof(Hint),
        typeof(string),
        typeof(TimeField),
        string.Empty);

    public static readonly BindableProperty FieldAutomationIdProperty = BindableProperty.Create(
        nameof(FieldAutomationId),
        typeof(string),
        typeof(TimeField),
        string.Empty);

    public static readonly BindableProperty IsOpenProperty = BindableProperty.Create(
        nameof(IsOpen),
        typeof(bool),
        typeof(TimeField),
        false,
        propertyChanged: OnIsOpenChanged);

    /// <summary>Raised when the open card is shown, so a page can close another open time field.</summary>
    public event EventHandler? Opened;

    /// <summary>Raised when the open card is closed with Done.</summary>
    public event EventHandler? Closed;

    /// <summary>Initializes the time field declared in its XAML.</summary>
    public TimeField()
    {
        ToggleCommand = new Command(() =>
        {
            if (IsEnabled)
                IsOpen = !IsOpen;
        });
        DoneCommand = new Command(() => IsOpen = false);
        SelectHourCommand = new Command<object>(parameter =>
        {
            if (parameter is ThemedTimeOptionItem item)
                ApplyTime(new TimeSpan(item.Value, Minute, 0));
        });
        SelectMinuteCommand = new Command<object>(parameter =>
        {
            if (parameter is ThemedTimeOptionItem item)
                ApplyTime(new TimeSpan(Hour, item.Value, 0));
        });
        for (var hour = 0; hour < 24; hour++)
            HourItems.Add(new ThemedTimeOptionItem(hour));
        for (var minute = 0; minute < 60; minute++)
            MinuteItems.Add(new ThemedTimeOptionItem(minute));
        InitializeComponent();
        VerticalOptions = LayoutOptions.Start;
        RefreshSelection();
    }

    /// <summary>The chosen time of day, kept in two-way sync with the caller.</summary>
    public TimeSpan Time
    {
        get => (TimeSpan)GetValue(TimeProperty);
        set => SetValue(TimeProperty, value);
    }

    /// <summary>The accessible name of the field.</summary>
    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    /// <summary>The spoken hint for the field.</summary>
    public string Hint
    {
        get => (string)GetValue(HintProperty);
        set => SetValue(HintProperty, value);
    }

    /// <summary>The test hook for the field button.</summary>
    public string FieldAutomationId
    {
        get => (string)GetValue(FieldAutomationIdProperty);
        set => SetValue(FieldAutomationIdProperty, value);
    }

    /// <summary>True while the hour and minute card is open.</summary>
    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    /// <summary>The time as shown in the closed field, always 24-hour (for example 08:58).</summary>
    public string TimeText => $"{Hour:00}:{Minute:00}";

    /// <summary>The spoken field name with the current time.</summary>
    public string AccessibilityText => string.IsNullOrEmpty(Description) ? TimeText : $"{Description}. {TimeText}";

    /// <summary>The hour rows of the open card.</summary>
    public ObservableCollection<ThemedTimeOptionItem> HourItems { get; } = [];

    /// <summary>The minute rows of the open card.</summary>
    public ObservableCollection<ThemedTimeOptionItem> MinuteItems { get; } = [];

    /// <summary>Opens or closes the time card.</summary>
    public ICommand ToggleCommand { get; }

    /// <summary>Closes the time card.</summary>
    public ICommand DoneCommand { get; }

    /// <summary>Chooses an hour row.</summary>
    public ICommand SelectHourCommand { get; }

    /// <summary>Chooses a minute row.</summary>
    public ICommand SelectMinuteCommand { get; }

    private int Hour
    {
        get
        {
            var total = Time;
            var hours = (int)Math.Floor(total.TotalHours) % 24;
            if (hours < 0) hours += 24;
            return hours;
        }
    }

    private int Minute
    {
        get
        {
            var minutes = Time.Minutes;
            return minutes < 0 ? minutes + 60 : minutes;
        }
    }

    private void ApplyTime(TimeSpan value)
    {
        var normalized = new TimeSpan(value.Hours, value.Minutes, 0);
        if (normalized != Time)
            Time = normalized;
        RefreshSelection();
        ScrollToSelection();
        if (IsOpen)
            PickerScroll.BringIntoView(this, () => IsOpen);
    }

    private static void OnTimeChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var field = (TimeField)bindable;
        field.OnPropertyChanged(nameof(TimeText));
        field.OnPropertyChanged(nameof(AccessibilityText));
        field.RefreshSelection();
    }

    private static void OnDescriptionChanged(BindableObject bindable, object oldValue, object newValue) =>
        ((TimeField)bindable).OnPropertyChanged(nameof(AccessibilityText));

    private static void OnIsOpenChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var field = (TimeField)bindable;
        if (newValue is true)
        {
            field.RefreshSelection();
            field.Opened?.Invoke(field, EventArgs.Empty);
            field.ScrollToSelection();
            PickerScroll.BringIntoView(field, () => field.IsOpen);
            return;
        }

        field.Closed?.Invoke(field, EventArgs.Empty);
        PickerScroll.KeepInView(field);
    }

    private void RefreshSelection()
    {
        foreach (var item in HourItems)
            item.IsSelected = item.Value == Hour;
        foreach (var item in MinuteItems)
            item.IsSelected = item.Value == Minute;
    }

    private void ScrollToSelection()
    {
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(60), () =>
        {
            if (!IsOpen)
                return;

            ScrollColumn(HourScroll, Hour);
            ScrollColumn(MinuteScroll, Minute);
        });
    }

    private static void ScrollColumn(ScrollView column, int index)
    {
        _ = column.ScrollToAsync(0, Math.Max(0, index * RowHeight - ColumnPadding), false);
    }
}
