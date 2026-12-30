using System.Windows.Input;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using MuscleCuties.UI.Controls.Shared;
using MuscleCuties.UI.Models.UI.Cycle;
using MuscleCuties.UI.Resources.Styles;
using MuscleCuties.UI.Services.Formatting;
using MuscleCuties.UI.Services.Localization;

namespace MuscleCuties.UI.Controls.Cycle;

/// <summary>
///     The month calendar: one drawn layer with the orbit's calm phase circles, and one transparent button per day on
///     top of it for the number, the tap and VoiceOver. The cells are built once and only refilled, so turning a month
///     does not rebuild anything.
/// </summary>
public sealed class CycleMonthGrid : Grid, IDrawable
{
    private const int DaysPerWeek = 7;
    private const int WeekRows = 6;
    private const double RowHeight = 48;
    private const float CircleRadius = 18f;
    private const float CircleCenterY = 20f;
    private const float MarkCenterY = 43f;
    private const float MarkRadius = 2.5f;
    private const float MarkSpacing = 8f;
    private const float EstimateAlpha = 0.32f;
    private const double DayAheadOpacity = 0.4;
    private const float PetalReach = 26f;

    public static readonly BindableProperty ItemsSourceProperty = BindableProperty.Create(
        nameof(ItemsSource),
        typeof(IReadOnlyList<CycleDayItem>),
        typeof(CycleMonthGrid),
        defaultValue: null,
        propertyChanged: (bindable, _, _) => ((CycleMonthGrid)bindable).UpdateDays());

    public static readonly BindableProperty SelectedDateProperty = BindableProperty.Create(
        nameof(SelectedDate),
        typeof(DateTime?),
        typeof(CycleMonthGrid),
        defaultValue: null,
        propertyChanged: (bindable, _, _) => ((CycleMonthGrid)bindable).UpdateDays());

    public static readonly BindableProperty IsPickingPastDayProperty = BindableProperty.Create(
        nameof(IsPickingPastDay),
        typeof(bool),
        typeof(CycleMonthGrid),
        defaultValue: false,
        propertyChanged: (bindable, _, _) => ((CycleMonthGrid)bindable).UpdateDays());

    public static readonly BindableProperty PickedDateProperty = BindableProperty.Create(
        nameof(PickedDate),
        typeof(DateTime?),
        typeof(CycleMonthGrid),
        defaultValue: null,
        propertyChanged: (bindable, _, _) => ((CycleMonthGrid)bindable).UpdateDays());

    public static readonly BindableProperty DaySelectedCommandProperty = BindableProperty.Create(
        nameof(DaySelectedCommand),
        typeof(ICommand),
        typeof(CycleMonthGrid),
        defaultValue: null,
        propertyChanged: (bindable, _, newValue) =>
        {
            foreach (var cell in ((CycleMonthGrid)bindable)._cells)
                cell.Command = (ICommand?)newValue;
        });

    public static readonly BindableProperty DayAnswerProperty = BindableProperty.Create(
        nameof(DayAnswer),
        typeof(CycleDayAnswer),
        typeof(CycleMonthGrid),
        defaultValue: null,
        propertyChanged: (bindable, _, _) => ((CycleMonthGrid)bindable).AnswerDay());

    private readonly Button[] _cells = new Button[DaysPerWeek * WeekRows];
    private readonly GraphicsView _circles;
    private readonly ThemeChangeObserver _themeObserver;
    private int _leadingOffset;
    private double _petals;

    /// <summary>Builds the weekday row, the drawn layer and the day buttons.</summary>
    public CycleMonthGrid()
    {
        RowSpacing = 0;
        ColumnSpacing = 0;
        for (var column = 0; column < DaysPerWeek; column++)
            ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (var row = 0; row < WeekRows; row++)
            RowDefinitions.Add(new RowDefinition(new GridLength(RowHeight)));

        AddWeekdayLabels();

        _circles = new GraphicsView { Drawable = this, InputTransparent = true };
        AutomationProperties.SetIsInAccessibleTree(_circles, false);
        this.Add(_circles, 0, 1);
        SetColumnSpan((BindableObject)_circles, DaysPerWeek);
        SetRowSpan((BindableObject)_circles, WeekRows);

        for (var index = 0; index < _cells.Length; index++)
        {
            var cell = CreateDayButton();
            _cells[index] = cell;
            this.Add(cell, index % DaysPerWeek, 1 + index / DaysPerWeek);
        }

        _themeObserver = new ThemeChangeObserver(_ => UpdateDays());
    }

    /// <summary>The days of one month, first to last.</summary>
    public IReadOnlyList<CycleDayItem>? ItemsSource
    {
        get => (IReadOnlyList<CycleDayItem>?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    /// <summary>The day the sheet has chosen: it gets a ring and is announced as selected.</summary>
    public DateTime? SelectedDate
    {
        get => (DateTime?)GetValue(SelectedDateProperty);
        set => SetValue(SelectedDateProperty, value);
    }

    /// <summary>True while the calendar asks for one past day: that day is filled, today is only outlined, and days ahead
    /// are pale and cannot be tapped.</summary>
    public bool IsPickingPastDay
    {
        get => (bool)GetValue(IsPickingPastDayProperty);
        set => SetValue(IsPickingPastDayProperty, value);
    }

    /// <summary>The day picked while <see cref="IsPickingPastDay" /> is on; null until she taps one.</summary>
    public DateTime? PickedDate
    {
        get => (DateTime?)GetValue(PickedDateProperty);
        set => SetValue(PickedDateProperty, value);
    }

    /// <summary>The day that was just logged; petals open on it once.</summary>
    public CycleDayAnswer? DayAnswer
    {
        get => (CycleDayAnswer?)GetValue(DayAnswerProperty);
        set => SetValue(DayAnswerProperty, value);
    }

    /// <summary>Receives the tapped day.</summary>
    public ICommand? DaySelectedCommand
    {
        get => (ICommand?)GetValue(DaySelectedCommandProperty);
        set => SetValue(DaySelectedCommandProperty, value);
    }

    /// <summary>Observes the app theme only while the calendar is on screen.</summary>
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        if (Handler is null)
            _themeObserver.Detach();
        else
            _themeObserver.Attach();
    }

    /// <summary>Draws the phase circles, today's accent circle and the marks for what was logged.</summary>
    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        var days = ItemsSource;
        if (days is null || days.Count == 0)
            return;

        var tokens = AppThemeResources.CurrentTokens;
        var columnWidth = dirtyRect.Width / DaysPerWeek;
        for (var index = 0; index < days.Count; index++)
        {
            var day = days[index];
            var slot = index + _leadingOffset;
            // The columns mirror themselves in a right-to-left layout; the app ships left-to-right only.
            var x = dirtyRect.X + columnWidth * (slot % DaysPerWeek + 0.5f);
            var top = dirtyRect.Y + (float)RowHeight * (slot / DaysPerWeek);

            if (_petals > 0 && DayAnswer is { } answer && day.Date?.Date == answer.Date)
                BloomPetals.DrawMoment(canvas, x, top + CircleCenterY, CircleRadius - 4f, PetalReach, _petals, tokens.Accent);

            if (IsAccentDay(day) || !day.IsNeutral)
            {
                canvas.FillColor = IsAccentDay(day) ? tokens.Accent : PhaseFill(day);
                canvas.FillCircle(x, top + CircleCenterY, CircleRadius);
            }

            if (IsPickingPastDay && day.IsToday && !IsAccentDay(day))
            {
                canvas.StrokeColor = tokens.Accent;
                canvas.StrokeSize = 1.5f;
                canvas.DrawCircle(x, top + CircleCenterY, CircleRadius);
            }

            if (!IsPickingPastDay && IsSelectedDay(day) && !day.IsToday)
            {
                canvas.StrokeColor = tokens.Accent;
                canvas.StrokeSize = 2f;
                canvas.DrawCircle(x, top + CircleCenterY, CircleRadius + 3f);
            }

            DrawMarks(canvas, day, x, top + MarkCenterY, tokens.Accent);
        }
    }

    /// <summary>Opens the petals on the logged day, or folds them when its entry was removed.</summary>
    private void AnswerDay()
    {
        if (DayAnswer is { } answer)
            BloomPetals.Play(this, answer.IsRemoved, moment =>
            {
                _petals = moment;
                _circles.Invalidate();
            });
    }

    /// <summary>The orbit's phase colour; a day still ahead is a lighter tint of it.</summary>
    private static Color PhaseFill(CycleDayItem day)
    {
        var fill = AppThemeResources.GetCyclePhaseColor(day.Phase);
        return day.IsPredictedFuture ? fill.WithAlpha(EstimateAlpha) : fill;
    }

    /// <summary>A filled dot for flow and an open one for symptoms, so the two differ without colour.</summary>
    private static void DrawMarks(ICanvas canvas, CycleDayItem day, float x, float y, Color color)
    {
        if (!day.HasFlowLog && !day.HasSymptomLog)
            return;

        var offset = day is { HasFlowLog: true, HasSymptomLog: true } ? MarkSpacing / 2f : 0f;
        if (day.HasFlowLog)
        {
            canvas.FillColor = color;
            canvas.FillCircle(x - offset, y, MarkRadius + 0.5f);
        }

        if (!day.HasSymptomLog)
            return;
        canvas.StrokeColor = color;
        canvas.StrokeSize = 1.5f;
        canvas.DrawCircle(x + offset, y, MarkRadius);
    }

    /// <summary>Refills the day buttons for the month and hides the ones outside it.</summary>
    private void UpdateDays()
    {
        var days = ItemsSource;
        var count = days?.Count ?? 0;
        _leadingOffset = count > 0 && days![0].Date is { } first ? ((int)first.DayOfWeek + 6) % DaysPerWeek : 0;
        var usedRows = (count + _leadingOffset + DaysPerWeek - 1) / DaysPerWeek;
        var lastRow = new GridLength(usedRows >= WeekRows ? RowHeight : 0);
        if (RowDefinitions[WeekRows].Height != lastRow)
            RowDefinitions[WeekRows].Height = lastRow;

        for (var index = 0; index < _cells.Length; index++)
        {
            var cell = _cells[index];
            var dayIndex = index - _leadingOffset;
            var day = dayIndex >= 0 && dayIndex < count ? days![dayIndex] : null;
            cell.IsVisible = day is not null;
            if (day is null)
                continue;

            cell.Text = day.DisplayDayLabel;
            cell.TextColor = NumberColor(day);
            cell.CommandParameter = day;
            var canPick = !IsPickingPastDay || day.Date?.Date <= DateTime.Today;
            cell.InputTransparent = !canPick;
            cell.Opacity = canPick ? 1 : DayAheadOpacity;
            SemanticProperties.SetDescription(cell, IsSelectedDay(day)
                ? $"{day.AccessibilityDescription}, {UiTextCatalog.Get("Cycle_Day_Selected")}"
                : day.AccessibilityDescription);
        }

        _circles.Invalidate();
    }

    /// <summary>True for the day the sheet has chosen.</summary>
    private bool IsSelectedDay(CycleDayItem day) =>
        (IsPickingPastDay ? PickedDate : SelectedDate) is { } selected && day.Date?.Date == selected.Date;

    /// <summary>True for the one day filled with the accent: the picked day while picking, today otherwise.</summary>
    private bool IsAccentDay(CycleDayItem day) => IsPickingPastDay ? IsSelectedDay(day) : day.IsToday;

    /// <summary>A number colour readable on its circle. The phase fills are pale in both appearances, so on Dusk a full
    /// circle takes the dark canvas colour instead of the light ink.</summary>
    private Color NumberColor(CycleDayItem day)
    {
        var tokens = AppThemeResources.CurrentTokens;
        if (IsAccentDay(day))
            return tokens.OnAccent;
        if (day.IsNeutral)
            return tokens.Muted;
        return tokens.Appearance == AdaptiveAppearance.Dusk && !day.IsPredictedFuture ? tokens.Canvas : tokens.Ink;
    }

    /// <summary>The Monday-first weekday names; VoiceOver reads full dates on the days instead.</summary>
    private void AddWeekdayLabels()
    {
        var monday = new DateTime(2024, 1, 1);
        for (var column = 0; column < DaysPerWeek; column++)
        {
            var label = new Label
            {
                Text = DisplayFormat.DayOfWeekInitial(monday.AddDays(column)),
                Style = Application.Current?.Resources["CaptionLabel"] as Style,
                HorizontalTextAlignment = TextAlignment.Center,
                LineBreakMode = LineBreakMode.NoWrap,
                Margin = new Thickness(0, 0, 0, 8)
            };
            AutomationProperties.SetIsInAccessibleTree(label, false);
            this.Add(label, column, 0);
        }
    }

    /// <summary>One transparent day button that fills its cell, so the whole cell takes the tap.</summary>
    private static Button CreateDayButton()
    {
        var button = new Button
        {
            BackgroundColor = Colors.Transparent,
            BorderWidth = 0,
            CornerRadius = 0,
            // The number sits on the circle, which leaves room for the marks under it.
            Padding = new Thickness(0, 0, 0, RowHeight - 2 * CircleCenterY),
            MinimumHeightRequest = RowHeight,
            MinimumWidthRequest = 0,
            LineBreakMode = LineBreakMode.NoWrap,
            FontFamily = AppThemeResources.GetRequired<string>("AppFontSemibold"),
            FontSize = AppThemeResources.GetDouble("UiFontSize15"),
            IsVisible = false
        };
        CappedTextSize.SetIsCompactControl(button, true);
        return button;
    }
}
