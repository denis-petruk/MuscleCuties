// Today's menu on the Nutrition page and the dish sheet behind each row.
// Part of NutritionViewModel; the plan itself lives in NutritionViewModel.MealPlan.cs.

using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.Services.Localization;

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>Joins the day's plan with the meals in the diary into one list, and says in one line how the day adds up.</summary>
public partial class NutritionViewModel
{
    private const float MicronutrientFloor = 0.95f;
    private static readonly ObservableCollection<MealItem> NoMealsList = [];

    private MealType? _dishDetailSlot;

    [ObservableProperty] private ObservableCollection<DayMenuRowItem> _dayMenuRows = [];
    [ObservableProperty]
    private string _dayMenuTruthText = string.Empty;
    [ObservableProperty] private DishDetailItem? _dishDetail;
    [ObservableProperty] private bool _isDishDetailVisible;

    /// <summary>True when the page lists today's menu, with the logged meals in it.</summary>
    public bool HasDayMenu => DayPlanMeals.Count > 0 && !HasDayPlanError;
    /// <summary>True when no menu could load and none was kept on the device.</summary>
    public bool IsDayMenuUnavailable => HasDayPlanError;
    /// <summary>The meals listed on their own, only while there is no menu to hold them.</summary>
    public ObservableCollection<MealItem> MealsOutsideMenu => HasDayMenu ? NoMealsList : Meals;
    /// <summary>True when the plain list of meals has its title.</summary>
    public bool ShowMealsTitle => !HasDayMenu;
    /// <summary>True when there is neither a menu nor a meal to show.</summary>
    public bool ShowNoMealsCard => !HasDayMenu && HasNoMeals;

    /// <summary>Opens the recipe of a row, or the breakdown of a meal without one.</summary>
    [RelayCommand]
    private void OpenDayMenuRow(DayMenuRowItem? row)
    {
        if (row?.Plan is { Suggestion: not null } plan)
        {
            _dishDetailSlot = plan.MealType;
            IsMealEntryModalVisible = false;
            RefreshDishDetail();
            IsDishDetailVisible = DishDetail is not null;
        }
        else if (row?.Meal is { } meal)
        {
            OpenMealBreakdownCommand.Execute(meal);
        }
    }

    /// <summary>Logs the dish of a row, or takes it out again when it was logged from the plan.</summary>
    [RelayCommand]
    private void ToggleDayMenuRow(DayMenuRowItem? row)
    {
        if (row is null) return;
        if (row.CanLog)
        {
            IsMealEntryModalVisible = false;
            BeginDayMenuAnswer(row.Plan);
            LogFromMenu(row.Plan);
        }
        else if (row.CanUndo)
        {
            HideLoggedNote();
            UndoPlannedMealCommand.Execute(row.Plan);
        }
        else
        {
            OpenDayMenuRow(row);
        }
    }

    /// <summary>Closes the dish sheet.</summary>
    [RelayCommand]
    private void CloseDishDetail()
    {
        IsDishDetailVisible = false;
        _dishDetailSlot = null;
    }

    /// <summary>Logs the dish on the sheet and returns to the menu, which shows it as done.</summary>
    [RelayCommand]
    private void LogDishDetail()
    {
        if (DishDetail?.Plan is not { CanLog: true } plan) return;
        CloseDishDetail();
        LogFromMenu(plan);
    }

    /// <summary>Takes the dish on the sheet out of the diary.</summary>
    [RelayCommand]
    private void UndoDishDetail()
    {
        if (DishDetail?.Plan is not { CanUndoLog: true } plan) return;
        HideLoggedNote();
        UndoPlannedMealCommand.Execute(plan);
    }

    /// <summary>Asks for another dish in the same slot; the sheet stays and shows it.</summary>
    [RelayCommand]
    private void ReplaceDishDetail()
    {
        if (DishDetail?.Plan is { CanRefresh: true } plan)
            RefreshDayMealCommand.Execute(plan);
    }

    /// <summary>Opens the dish in the meal editor to change foods and grams before logging.</summary>
    [RelayCommand]
    private void AdjustDishDetail()
    {
        if (DishDetail?.Plan is not { CanLog: true } plan) return;
        CloseDishDetail();
        UsePlannedMealCommand.Execute(plan);
    }

    partial void OnDayPlanMealsChanged(ObservableCollection<DayMealPlanItem>? oldValue, ObservableCollection<DayMealPlanItem> newValue)
    {
        if (oldValue is not null) oldValue.CollectionChanged -= OnDayPlanCardsChanged;
        newValue.CollectionChanged += OnDayPlanCardsChanged;
        RefreshDayMenu();
    }

    private void OnDayPlanCardsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs args) => RefreshDayMenu();

    partial void OnDayPlanErrorChanged(string value) => RefreshDayMenu();

    /// <summary>Rebuilds the menu from the plan and the diary. Only rows that changed are replaced, so the list keeps its place.</summary>
    private void RefreshDayMenu()
    {
        if (_isBulkLoading) return;
        var rows = BuildDayMenuRows();
        if (rows.Count == DayMenuRows.Count)
        {
            for (var i = 0; i < rows.Count; i++)
                if (DayMenuRows[i] != rows[i])
                    DayMenuRows[i] = rows[i];
        }
        else
        {
            DayMenuRows = new ObservableCollection<DayMenuRowItem>(rows);
        }

        DescribeDayMenu();
        RefreshPlannedNow();
        HideFailedLoggedNote();
        if (_dishDetailSlot is not null) RefreshDishDetail();
        OnPropertyChanged(nameof(HasDayMenu));
        OnPropertyChanged(nameof(NextPlannedMeal));
        OnPropertyChanged(nameof(AllPlannedMealsEaten));
        OnPropertyChanged(nameof(IsNextMealDueNow));
        OnPropertyChanged(nameof(IsNextMealPassed));
        OnPropertyChanged(nameof(IsDayMenuUnavailable));
        OnPropertyChanged(nameof(MealsOutsideMenu));
        OnPropertyChanged(nameof(ShowMealsTitle));
        OnPropertyChanged(nameof(ShowNoMealsCard));
    }

    private List<DayMenuRowItem> BuildDayMenuRows()
    {
        var rows = new List<DayMenuRowItem>();
        var extras = new List<DayMenuRowItem>();
        if (!HasDayMenu) return rows;

        var meals = Meals.ToList();
        foreach (var plan in DayPlanMeals)
        {
            var logged = _dayPlan?.LoggedIn(plan.MealType.ToString())?.RequestId;
            var fromPlan = plan.IsAlreadyLogged && plan.IsLoggedFromPlan;
            var own = fromPlan ? meals.FirstOrDefault(meal => meal.HistoryId == logged) : null;
            var others = meals.Where(meal => !ReferenceEquals(meal, own) && SlotOf(meal) == plan.MealType).ToList();
            // A slot filled from the diary lists what was eaten instead of a dish that is not planned any more.
            var keepsDish = !plan.IsAlreadyLogged || fromPlan || others.Count == 0;
            if (keepsDish)
                rows.Add(ToMenuRow(plan, own));
            // What was eaten next to a planned dish is listed after the planned meals.
            (keepsDish ? extras : rows).AddRange(others.Select(meal => ToMenuRow(meal) with { IsExtra = keepsDish }));
            meals.RemoveAll(meal => ReferenceEquals(meal, own) || others.Contains(meal));
        }

        rows.AddRange(extras);
        rows.AddRange(meals.Select(ToMenuRow));
        MarkNextRow(rows);
        // Next open meal first, the other open meals after it, eaten ones at the bottom.
        return [.. rows.Where(row => row.IsNext), .. rows.Where(row => !row.IsNext && !row.IsDone), .. rows.Where(row => row.IsDone)];
    }

    private DayMealPlanItem? _answeringPlan;

    /// <summary>
    /// A row tapped to eat keeps its place at the top for the length of the check, so the check is seen before the
    /// row moves to the eaten list. The save itself has already started and is never waited for.
    /// </summary>
    private void BeginDayMenuAnswer(DayMealPlanItem? plan)
    {
        if (plan is null) return;
        _answeringPlan = plan;
        EndDayMenuAnswerAfterCheck();
    }

    private async void EndDayMenuAnswerAfterCheck()
    {
        await Task.Delay(DayMenuAnswerMilliseconds);
        _answeringPlan = null;
        RefreshDayMenu();
    }

    private const int DayMenuAnswerMilliseconds = 450;

    private static bool SameMeal(DayMealPlanItem a, DayMealPlanItem b) => a.MealType == b.MealType && a.MealTitle == b.MealTitle;

    /// <summary>Marks the open planned meal the clock points to, or the first open one, as the next. Same choice as the quick add.</summary>
    private void MarkNextRow(List<DayMenuRowItem> rows)
    {
        // A meal just answered stays first, with its check drawn, until the hold is over.
        var answering = _answeringPlan;
        if (answering is null && NextOpenPlan() is not { } next) return;
        var plan = answering ?? NextOpenPlan()!;
        var index = rows.FindIndex(row => row.Plan is { } shown && SameMeal(shown, plan));
        if (index >= 0) rows[index] = rows[index] with { IsNext = true, IsOverdue = IsSlotPassed(plan.MealType) };
    }

    private static MealType SlotOf(MealItem meal) =>
        Enum.TryParse<MealType>(meal.MealType, true, out var slot) && Enum.IsDefined(slot) ? slot : MealType.Snack;

    private static DayMenuRowItem ToMenuRow(MealItem meal) => new(SlotOf(meal), meal.DisplayName,
        CaloriesAndProtein(meal.Macros), string.Empty, string.Empty, FoodTileArt.ForLoggedMeal(meal.Name), IsDone: true, null, meal);

    private static DayMenuRowItem ToMenuRow(DayMealPlanItem plan, MealItem? meal)
    {
        var dish = plan.Suggestion;
        var detail = plan.IsPending ? plan.TargetSummaryText
            : dish is null || plan.IsRefreshing ? plan.MealSummaryText
            : dish.MinutesText.Length == 0 ? CaloriesAndProtein(dish.Macros)
            : $"{dish.MinutesText} · {CaloriesAndProtein(dish.Macros)}";
        var side = dish is { HasSides: true }
            ? UiTextCatalog.Format("Nutrition_DayMenu_SideFormat",
                string.Join(", ", dish.Sides.Select(item => PlainName.Side(PlanFoodLookup.DisplayName(item.Name, item.NameRu)))))
            : string.Empty;
        return new DayMenuRowItem(plan.MealType, plan.MealTitle, detail, side, plan.NoteText,
            FoodTileArt.ForDish(dish), plan.IsAlreadyLogged, plan, meal);
    }

    private static string CaloriesAndProtein(NutritionMacros macros) => UiTextCatalog.Format("Nutrition_MealCards_DetailFormat",
        DisplayFormat.WholeNumber(macros.Calories), DisplayFormat.WholeNumber(macros.Protein));

    /// <summary>Fills the closed dish sheet with the next open meal, so its rows are built before the tap.</summary>
    public void PrepareNextRecipe()
    {
        if (IsDishDetailVisible || NextOpenPlan() is not { } plan) return;
        _dishDetailSlot = plan.MealType;
        RefreshDishDetail();
    }

    private void RefreshDishDetail()
    {
        var plan = DayPlanMeals.FirstOrDefault(item => item.MealType == _dishDetailSlot);
        if (plan is not null && DishDetail is { } shown && shown.Plan == plan) return;
        if (DishDetailItem.Create(plan, FoodTileArt.ForDish(plan?.Suggestion)) is { } detail)
            DishDetail = detail;
        else if (IsDishDetailVisible)
            CloseDishDetail();
    }
}
