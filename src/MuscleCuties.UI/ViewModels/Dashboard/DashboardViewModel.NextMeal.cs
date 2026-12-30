// Today's quiet next-meal card under the workout card. The plan and its saving belong to the nutrition view model;
// this part only reads the next open meal from it and decides which button is filled.

using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MuscleCuties.UI.Models.UI.Common;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.ViewModels.Nutrition;

namespace MuscleCuties.UI.ViewModels.Dashboard;

public partial class DashboardViewModel
{
    /// <summary>How long the answered meal stays on the card while its check is drawn; the save never waits for it.</summary>
    internal const int NextMealAnswerMilliseconds = 450;

    /// <summary>Repeated taps on "I ate this" within 600 ms after an accepted one are ignored, with or without motion.</summary>
    private readonly RepeatTapGuard _nextMealTapGuard = new(600, () => Environment.TickCount64);

    private NutritionViewModel? _nutrition;
    // The meal just answered. It stays on the card while its check is drawn.
    private DayMealPlanItem? _answering;
    private CancellationTokenSource? _answerHold;

    /// <summary>False under Reduce Motion: the card moves on at once and no check is held.</summary>
    public bool AnswerWithMotion { get; set; } = true;

    /// <summary>True while the answered meal's check is drawn on the card.</summary>
    public bool IsNextMealAnswering { get; private set; }

    /// <summary>Logs the next meal, or takes the one logged last back out. Both are no-ops without a day plan.</summary>
    public IRelayCommand EatNextMealCommand { get; private set; } = new RelayCommand(() => { });
    /// <summary>Takes back the meal logged last from this card.</summary>
    public IRelayCommand UndoNextMealCommand { get; private set; } = new RelayCommand(() => { });
    /// <summary>Opens the Nutrition page with the recipe of the next meal on its sheet.</summary>
    public IAsyncRelayCommand OpenNextRecipeCommand { get; private set; } = new AsyncRelayCommand(() => Task.CompletedTask);

    private void AttachNextMeal(NutritionViewModel? nutrition)
    {
        _nutrition = nutrition;
        if (nutrition is null) return;
        EatNextMealCommand = new RelayCommand(EatNextMeal);
        UndoNextMealCommand = new RelayCommand(() => nutrition.UndoLastLoggedPlannedMealCommand.Execute(null));
        OpenNextRecipeCommand = new AsyncRelayCommand(OpenNextRecipeAsync);
        nutrition.PropertyChanged += OnNutritionChangedForToday;
    }

    // The save starts at once. The card keeps the answered meal for a moment so its check can be drawn, then moves on.
    private void EatNextMeal()
    {
        if (_nutrition is null || NextMeal is not { } meal) return;
        // A second tap within the guard is the same tap: the card has not moved on yet, so it would log the same meal again.
        if (!_nextMealTapGuard.TryAccept()) return;
        _answerHold?.Cancel();
        _answerHold?.Dispose();
        _answerHold = null;
        _nutrition.LogNextPlannedMealCommand.Execute(null);
        if (!AnswerWithMotion)
        {
            _answering = null;
            IsNextMealAnswering = false;
            NotifyNextMeal();
            return;
        }

        var hold = new CancellationTokenSource();
        _answerHold = hold;
        _answering = meal;
        IsNextMealAnswering = true;
        NotifyNextMeal();
        _ = EndAnswerAsync(hold.Token);
    }

    private async Task EndAnswerAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(NextMealAnswerMilliseconds, token);
        }
        catch (OperationCanceledException)
        {
            // A newer tap owns the card now.
            return;
        }

        _answering = null;
        IsNextMealAnswering = false;
        NotifyNextMeal();
    }

    private async Task OpenNextRecipeAsync()
    {
        await _openNutritionAsync();
        _nutrition?.OpenNextRecipe();
    }

    private void OnNutritionChangedForToday(object? sender, PropertyChangedEventArgs e) => NotifyNextMeal();

    private void NotifyNextMeal()
    {
        foreach (var property in new[]
                 {
                     nameof(ShowNextMealOpen), nameof(ShowNextMealAllEaten), nameof(ShowNextMealLogged),
                     nameof(NextMealEyebrow), nameof(NextMealTitle), nameof(NextMealShortTitle), nameof(NextMealDetail), nameof(NextMealPortions),
                     nameof(NextMealLoggedText), nameof(NextMealLoggedAccessibilityText), nameof(NextMealPicture),
                     nameof(ShowNextMealFailed),
                     nameof(MealTakesFill), nameof(WorkoutButtonFilled), nameof(WorkoutButtonOutlined),
                     nameof(MealButtonFilled), nameof(MealButtonOutlined), nameof(NextMealAccessibilityText),
                     nameof(IsNextMealAnswering)
                 })
            OnPropertyChanged(property);
    }

    private DayMealPlanItem? NextMeal => _nutrition?.NextPlannedMeal;

    // The meal on the card: the one just answered while its check is drawn, else the next open one.
    private DayMealPlanItem? DisplayedMeal => _answering ?? NextMeal;

    /// <summary>True when an open meal is next in the day.</summary>
    public bool ShowNextMealOpen => DisplayedMeal is not null;
    /// <summary>True when every planned meal is already in the diary: the card says so instead of offering one.</summary>
    public bool ShowNextMealAllEaten => _nutrition?.AllPlannedMealsEaten == true && _answering is null;
    /// <summary>True right after a meal was logged from this card, until another meal is logged: its Undo stays here.</summary>
    public bool ShowNextMealLogged => _nutrition?.LastLoggedPlannedMeal is not null;

    /// <summary>True when the last "I ate this" did not save: the line says so, and "I ate this" tries again.</summary>
    public bool ShowNextMealFailed => _nutrition?.NextMealFailed == true;

    /// <summary>The failure line under the card.</summary>
    public string NextMealFailedText => UiTextCatalog.Get("Dashboard_Today_NextMealFailed");

    /// <summary>"Next meal · Lunch" while the slot is current or upcoming; "Not logged yet · Breakfast" once its time has passed.</summary>
    public string NextMealEyebrow => DisplayedMeal is { } meal
        ? UiTextCatalog.Format(_nutrition?.IsSlotPassed(meal.MealType) == true
            ? "Dashboard_Today_NotLoggedFormat" : "Dashboard_Today_NextMealEyebrowFormat", meal.MealTypeLabel)
        : string.Empty;

    /// <summary>The dish name.</summary>
    public string NextMealTitle => DisplayedMeal?.MealTitle ?? string.Empty;

    /// <summary>The dish name as the card draws it.</summary>
    public string NextMealShortTitle => LoggedMealName.Short(NextMealTitle);

    /// <summary>The dish picture: the same two or three ingredient tile as the day menu.</summary>
    public TileArt? NextMealPicture => DisplayedMeal?.Suggestion is { } dish ? FoodTileArt.ForDish(dish) : null;

    /// <summary>Minutes and calories of the dish, on one line.</summary>
    public string NextMealDetail => DisplayedMeal?.Suggestion is { } dish
        ? string.Join(" · ", new[] { dish.MinutesText, dish.CaloriesText }.Where(part => part.Length > 0))
        : string.Empty;

    /// <summary>The first foods of the dish with their portions in household units, for example "Oats 60 g ≈ 1/2 cup".</summary>
    public string NextMealPortions => DisplayedMeal?.Suggestion is { } dish
        ? string.Join(" · ", dish.Ingredients.Take(3).Select(line => $"{line.Name} {line.AmountText}"))
        : string.Empty;

    /// <summary>Screen reader line for the whole card.</summary>
    public string NextMealAccessibilityText => string.Join(". ",
        new[] { NextMealEyebrow, NextMealTitle, NextMealDetail, NextMealPortions }.Where(part => part.Length > 0));

    /// <summary>The status line under the card: "In your diary", short, so Undo fits on the same line.</summary>
    public string NextMealLoggedText => _nutrition?.LastLoggedPlannedMeal is not null
        ? UiTextCatalog.Get("Dashboard_Today_InDiary") : string.Empty;

    /// <summary>The same status with the dish name, for the screen reader.</summary>
    public string NextMealLoggedAccessibilityText => _nutrition?.LastLoggedPlannedMeal is { } logged
        ? UiTextCatalog.Format("Dashboard_Today_NextMealLoggedFormat", logged.MealTitle) : string.Empty;

    /// <summary>
    /// One filled block at a time. The meal is filled when it is due now, or when there is no workout to start;
    /// otherwise the workout keeps the fill and the meal is outlined. A workout already started always keeps it.
    /// </summary>
    public bool MealTakesFill => ShowNextMealOpen && (IsNextMealDueNow && !ReadyWorkout.CanResume || !ShowTodayPrimaryAction);

    /// <summary>The workout's filled button, unless the meal takes the fill.</summary>
    public bool WorkoutButtonFilled => ShowTodayPrimaryAction && !MealTakesFill;
    /// <summary>The workout's outlined button, used while the meal takes the fill.</summary>
    public bool WorkoutButtonOutlined => ShowTodayPrimaryAction && MealTakesFill;
    /// <summary>The meal's filled button.</summary>
    public bool MealButtonFilled => ShowNextMealOpen && MealTakesFill && !IsNextMealAnswering;
    /// <summary>The meal's outlined button, used while the workout keeps the fill.</summary>
    public bool MealButtonOutlined => ShowNextMealOpen && !MealTakesFill && !IsNextMealAnswering;

    private bool IsNextMealDueNow => _nutrition?.IsNextMealDueNow == true;
}

/// <summary>Accepts a tap, then refuses every tap for the window after it. The clock is passed in so the rule is tested without waiting.</summary>
internal sealed class RepeatTapGuard(int windowMilliseconds, Func<long> clockMilliseconds)
{
    private long? _acceptedAt;

    /// <summary>True when the tap goes ahead; false when it repeats an accepted one within the window.</summary>
    public bool TryAccept()
    {
        var now = clockMilliseconds();
        if (_acceptedAt is { } last && now - last < windowMilliseconds) return false;
        _acceptedAt = now;
        return true;
    }
}
