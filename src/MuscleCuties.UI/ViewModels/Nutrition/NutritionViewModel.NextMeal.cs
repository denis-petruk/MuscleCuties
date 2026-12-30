// The next open meal of today's plan, as Today and the day menu show it, and the one-tap log and undo for it.
// Part of NutritionViewModel; the plan and its saving stay in NutritionViewModel.MealPlan.cs.

using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.UI.Models.UI.Nutrition;

namespace MuscleCuties.UI.ViewModels.Nutrition;

public partial class NutritionViewModel
{
    /// <summary>
    /// What Today logged last, with the day and account it was logged under. Undo acts only while all of them still
    /// match, so an old line can never remove another meal.
    /// </summary>
    private sealed class NextMealLog(DateOnly day, int accountRevision, MealType slot)
    {
        public DateOnly Day { get; } = day;
        public int AccountRevision { get; } = accountRevision;
        public MealType Slot { get; } = slot;
        /// <summary>The request id the save was stored under; set once the save has been answered.</summary>
        public Guid? RequestId { get; set; }
        /// <summary>The save of this log, so Undo can wait for it.</summary>
        public Task Save { get; set; } = Task.CompletedTask;
    }

    private NextMealLog? _nextMealLog;

    /// <summary>The plan slot logged last from Today, kept so its Undo stays on screen until another meal is logged.</summary>
    [ObservableProperty]
    private DayMealPlanItem? _lastLoggedPlannedMeal;

    /// <summary>True when the last "I ate this" from Today did not save: Today says so and offers one more try.</summary>
    [ObservableProperty]
    private bool _nextMealFailed;

    /// <summary>The open planned meal that comes next: the one the clock points to, else the first open one. Null when none is open or the plan is not for today.</summary>
    public DayMealPlanItem? NextPlannedMeal => NextOpenPlan();

    /// <summary>True when the plan on screen is for today. After midnight it is not, and Today hides its meal card.</summary>
    public bool IsPlanForToday => HasDayMenu && _dayPlanDate == DateOnly.FromDateTime(DateTime.Today);

    /// <summary>True when the next open meal is the one the clock points to right now.</summary>
    public bool IsNextMealDueNow => NextOpenPlan() is { } plan && plan.MealType == GuessNextMealType();

    /// <summary>True when the day has a plan and every planned meal is already in the diary.</summary>
    public bool AllPlannedMealsEaten => IsPlanForToday && DayPlanMeals.All(meal => meal.IsAlreadyLogged);

    /// <summary>Logs the next open meal with one tap, the same way the day menu's check does.</summary>
    [RelayCommand]
    private void LogNextPlannedMeal()
    {
        if (NextOpenPlan() is not { CanLog: true } plan) return;
        var log = new NextMealLog(_dayPlanDate, _accountRevision, plan.MealType);
        _nextMealLog = log;
        LastLoggedPlannedMeal = plan;
        NextMealFailed = false;
        var save = LogPlannedMealCommand.ExecuteAsync(plan);
        log.Save = AwaitNextMealSaveAsync(log, save);
        LogFromMenu(plan, save);
    }

    /// <summary>
    /// Takes the meal logged last out of the diary again. A save still running is awaited first, so the undo never
    /// runs before the meal is stored. The line clears only when the undo has gone through.
    /// </summary>
    [RelayCommand]
    private async Task UndoLastLoggedPlannedMealAsync()
    {
        if (_nextMealLog is not { } log) return;
        await log.Save;
        if (!IsSameNextMealLog(log) || PlanCard(log.Slot) is not { CanUndoLog: true } card) return;
        await UndoPlannedMealCommand.ExecuteAsync(card);
        if (ReferenceEquals(log, _nextMealLog) && PlanCard(log.Slot) is not { IsAlreadyLogged: true }) ForgetNextMealLog();
    }

    /// <summary>Forgets Today's last log: after a day or account change, or when its slot was undone from elsewhere.</summary>
    private void ForgetNextMealLog()
    {
        _nextMealLog = null;
        LastLoggedPlannedMeal = null;
        NextMealFailed = false;
    }

    /// <summary>Waits for the save of a Today log. A save that did not arrive opens the slot again and says so on Today.</summary>
    private async Task AwaitNextMealSaveAsync(NextMealLog log, Task save)
    {
        try
        {
            await save;
        }
        catch (Exception)
        {
            // LogPlannedMealAsync reports its own failure on the plan; the check below handles the card.
        }

        if (!ReferenceEquals(log, _nextMealLog) || !IsSameDayAndAccount(log)) return;
        if (PlanCard(log.Slot) is { IsAlreadyLogged: true })
        {
            log.RequestId = _dayPlan?.LoggedIn(log.Slot.ToString())?.RequestId;
            return;
        }

        _nextMealLog = null;
        LastLoggedPlannedMeal = null;
        NextMealFailed = true;
    }

    // Undo acts only on the log it was made for: same day, same account, and the same stored request when one is known.
    private bool IsSameNextMealLog(NextMealLog log) =>
        ReferenceEquals(log, _nextMealLog) && IsSameDayAndAccount(log) &&
        (log.RequestId is null || _dayPlan?.LoggedIn(log.Slot.ToString())?.RequestId == log.RequestId);

    private bool IsSameDayAndAccount(NextMealLog log) =>
        log.Day == _dayPlanDate && log.AccountRevision == _accountRevision && IsPlanForToday;

    /// <summary>Opens the recipe of the next open meal on the Nutrition page's dish sheet.</summary>
    public void OpenNextRecipe()
    {
        if (NextOpenPlan() is not { } plan) return;
        _dishDetailSlot = plan.MealType;
        IsMealEntryModalVisible = false;
        RefreshDishDetail();
        IsDishDetailVisible = DishDetail is not null;
    }

    /// <summary>True when the slot's time window has ended: breakfast to 11, lunch to 15, a snack to 17, dinner to 22.</summary>
    public bool IsSlotPassed(MealType slot)
    {
        var hour = _clock.GetLocalNow().Hour;
        return slot switch
        {
            MealType.Breakfast => hour >= 11,
            MealType.Lunch => hour >= 15,
            MealType.Snack => hour >= 17,
            MealType.Dinner => hour >= 22,
            _ => false
        };
    }

    /// <summary>True when the next open meal's time has passed, so the card says it is not logged yet.</summary>
    public bool IsNextMealPassed => NextOpenPlan() is { } plan && IsSlotPassed(plan.MealType);

    /// <summary>The rule for "next": the open slot the clock points to, else the first open slot of the day. Nothing when the plan is not for today.</summary>
    private DayMealPlanItem? NextOpenPlan()
    {
        if (!IsPlanForToday) return null;
        var open = DayPlanMeals.Where(meal => meal.CanLog).ToList();
        var now = GuessNextMealType();
        return open.FirstOrDefault(meal => meal.MealType == now) ?? open.FirstOrDefault();
    }
}
