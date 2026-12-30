// Month calendar, day selection, and the phase shown for a chosen day.
// Second half of CycleViewModel; see its declaration for the full contract.

using MuscleCuties.UI.Models.UI.Cycle;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;

namespace MuscleCuties.UI.ViewModels.Cycle;

/// <summary>The calendar half of the cycle page: the month grid, its month-to-month navigation and the day the page is
/// focused on. Every month is built from the overview already in memory, so turning a page never waits for a call.</summary>
public partial class CycleViewModel
{
    private const int EarliestCalendarYear = 1970;
    private const int LatestCalendarYear = 2100;
    private const int LoadedMonthsBack = 12;
    private const int LoadedMonthsAhead = 2;

    private static readonly CycleOverviewSnapshot NoOverview = new(
        new CyclePredictionSummary(false, null, 0, 0, CyclePhase.Unknown, null, 0, null, null, null, string.Empty),
        [], [], []);

    private readonly Dictionary<DateTime, ObservableCollection<CycleDayItem>> _preparedMonths = new();
    private CycleOverviewSnapshot? _calendarOverview;
    private DateTime _calendarStart;
    private DateTime _preparedFor;
    private DateTime? _requestedCalendarStart;
    private int _calendarLoadVersion;
    private int _earlierMonthsVersion;
    [ObservableProperty] private string _calendarNavigationStatusText = string.Empty;
    [ObservableProperty] private CycleCalendarLegend _calendarLegend = new([]);
    [ObservableProperty] private DateTime _displayedMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    [ObservableProperty] private DateTime _selectedDate = DateTime.Today;

    /// <summary>Opens the tapped day.</summary>
    public RelayCommand<CycleDayItem> SelectCalendarDayCommand { get; private set; } = null!;
    /// <summary>Steps the calendar one month back.</summary>
    public RelayCommand PreviousMonthCommand { get; private set; } = null!;
    /// <summary>Steps the calendar one month forward.</summary>
    public RelayCommand NextMonthCommand { get; private set; } = null!;
    /// <summary>Returns the calendar to today.</summary>
    public RelayCommand ReturnToTodayCommand { get; private set; } = null!;

    /// <summary>True when the displayed month is the current one.</summary>
    public bool IsViewingCurrentMonth =>
        DisplayedMonth.Year == CurrentDate.Year && DisplayedMonth.Month == CurrentDate.Month;

    /// <summary>True when a calendar navigation status line is shown.</summary>
    public bool HasCalendarNavigationStatus => !string.IsNullOrWhiteSpace(CalendarNavigationStatusText);

    /// <summary>The background read of months older than the loaded window; completed when none is running.</summary>
    internal Task EarlierMonthsTask { get; private set; } = Task.CompletedTask;

    /// <summary>Wires the calendar's commands to their handlers.</summary>
    private void InitializeCalendarCommands()
    {
        SelectCalendarDayCommand = new RelayCommand<CycleDayItem>(SelectCalendarDay);
        PreviousMonthCommand = new RelayCommand(() => ChangeDisplayedMonth(-1));
        NextMonthCommand = new RelayCommand(() => ChangeDisplayedMonth(1));
        ReturnToTodayCommand = new RelayCommand(ReturnToToday);
    }

    /// <summary>The first day of the month a date is in.</summary>
    private static DateTime MonthOf(DateTime date) => new(date.Year, date.Month, 1);

    /// <summary>The range the tab asks for: a year back for the completed cycles, two months ahead for the estimates.
    /// It depends on today only, so browsing months never replaces the saved copy of the tab.</summary>
    private (DateTime Start, DateTime End) CurrentRange()
    {
        var month = MonthOf(CurrentDate);
        return (month.AddMonths(-LoadedMonthsBack), month.AddMonths(LoadedMonthsAhead + 1).AddDays(-1));
    }

    /// <summary>Moves the grid by whole months. The month is already prepared, so it is on screen at once.</summary>
    private void ChangeDisplayedMonth(int offset)
    {
        var firstDay = MonthOf(DisplayedMonth);
        if ((offset < 0 && firstDay.Year == EarliestCalendarYear && firstDay.Month == 1) ||
            (offset > 0 && firstDay.Year == LatestCalendarYear && firstDay.Month == 12))
            return;

        CalendarNavigationStatusText = string.Empty;
        DisplayedMonth = firstDay.AddMonths(offset);
        ShowDisplayedMonth();
    }

    /// <summary>Comes back to the month that holds today and selects today, so a user lost in past months has one way
    /// back.</summary>
    private void ReturnToToday()
    {
        CalendarNavigationStatusText = string.Empty;
        SelectedDate = CurrentDate;
        DisplayedMonth = MonthOf(CurrentDate);
        ShowDisplayedMonth();
    }

    /// <summary>Takes a new overview as the calendar's source and repaints the month on screen from it.</summary>
    private void SetCalendarSource(CycleOverviewSnapshot overview, DateOnly start)
    {
        Interlocked.Increment(ref _earlierMonthsVersion);
        _requestedCalendarStart = null;
        _calendarOverview = overview;
        _calendarStart = start.ToDateTime(TimeOnly.MinValue);
        _preparedMonths.Clear();
        ShowDisplayedMonth();
    }

    /// <summary>Drops the calendar's source and every prepared month.</summary>
    private void ClearCalendarSource()
    {
        Interlocked.Increment(ref _earlierMonthsVersion);
        _requestedCalendarStart = null;
        _calendarOverview = null;
        _preparedMonths.Clear();
        CalendarDays = new ObservableCollection<CycleDayItem>();
    }

    /// <summary>Shows the displayed month and prepares the months on both sides of it.</summary>
    private void ShowDisplayedMonth()
    {
        var month = MonthOf(DisplayedMonth);
        CalendarDays = MonthDays(month);
        SyncCalendarSelection();
        if (month > new DateTime(EarliestCalendarYear, 1, 1)) MonthDays(month.AddMonths(-1));
        if (month < new DateTime(LatestCalendarYear, 12, 1)) MonthDays(month.AddMonths(1));
        EnsureEarlierMonths(month);
    }

    /// <summary>The cells of one month, built once per overview.</summary>
    private ObservableCollection<CycleDayItem> MonthDays(DateTime month)
    {
        if (_preparedFor != CurrentDate)
        {
            // Past midnight "today" and the estimates ahead move by a day.
            _preparedMonths.Clear();
            _preparedFor = CurrentDate;
        }

        if (_preparedMonths.TryGetValue(month, out var prepared))
            return prepared;

        var overview = _calendarOverview ?? NoOverview;
        var days = BuildCalendarDays(overview.Prediction, overview.PhaseLogs, overview.History, month, CurrentDate,
            SelectedDate, UseDarkTheme, overview.Symptoms);
        if (_calendarOverview is not null)
            _preparedMonths[month] = days;
        return days;
    }

    /// <summary>Reads one more year when the user gets close to the start of what is loaded.</summary>
    private void EnsureEarlierMonths(DateTime month)
    {
        if (_calendarOverview is null || month.Year <= EarliestCalendarYear + 1)
            return;

        var needed = month.AddMonths(-1);
        var baseStart = CurrentRange().Start;
        if (needed >= baseStart || needed >= (_requestedCalendarStart ?? _calendarStart))
            return;

        var start = month.AddMonths(-LoadedMonthsBack);
        _requestedCalendarStart = start;
        EarlierMonthsTask = LoadEarlierMonthsAsync(start, Interlocked.Increment(ref _earlierMonthsVersion));
    }

    /// <summary>Widens the calendar's source to an earlier start. The month on screen stays while the read runs, and the
    /// result never touches today's summary or the saved copy.</summary>
    private async Task LoadEarlierMonthsAsync(DateTime start, int version)
    {
        try
        {
            var overview = await _overview.LoadAsync(start, CurrentRange().End);
            if (version != Volatile.Read(ref _earlierMonthsVersion)) return;
            if (overview is null) throw new InvalidOperationException("The cycle overview returned no data.");
            CalendarNavigationStatusText = string.Empty;
            SetCalendarSource(overview, DateOnly.FromDateTime(start));
        }
        catch (Exception ex)
        {
            if (version != Volatile.Read(ref _earlierMonthsVersion)) return;
            Trace.WriteLine($"[Cycle] Earlier months load failed ({ex.GetType().Name}).");
            _requestedCalendarStart = null;
            CalendarNavigationStatusText = UiTextCatalog.Get("Cycle_Calendar_LoadFailed");
        }
    }

    partial void OnCalendarDaysChanged(ObservableCollection<CycleDayItem> value) => CalendarLegend = new(value);

    /// <summary>Refreshes the month label when the displayed month changes.</summary>
    partial void OnDisplayedMonthChanged(DateTime value)
    {
        OnPropertyChanged(nameof(CurrentMonthLabel));
        OnPropertyChanged(nameof(IsViewingCurrentMonth));
    }

    /// <summary>Refreshes the status flag when the text changes.</summary>
    partial void OnCalendarNavigationStatusTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasCalendarNavigationStatus));
    }

    /// <summary>Focuses a day and opens its detail.</summary>
    private void SelectCalendarDay(CycleDayItem? day)
    {
        if (day?.Date is not { } date || IsPhaseHidden) return;

        if (IsFirstPeriodEntry)
        {
            SelectFirstPeriodStartDay(date);
            return;
        }

        if (!IsDatePhaseModalVisible)
            _selectedDateBeforeCalendarEdit = SelectedDate;

        SelectedDate = date;
        SyncCalendarSelection();
        OpenCalendarDay(day);
    }

    /// <summary>Marks the focused day's cell, so the grid agrees with the detail above it.</summary>
    private void SyncCalendarSelection()
    {
        var target = SelectedDate.Date;
        foreach (var day in CalendarDays)
            day.IsSelected = day.Date?.Date == target;
    }
}
