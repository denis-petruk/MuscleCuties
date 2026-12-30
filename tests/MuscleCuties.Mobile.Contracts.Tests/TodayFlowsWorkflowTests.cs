using MuscleCuties.Core.Services.Health;
using MuscleCuties.Core.Services.Auth;
using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.UI.Navigation;
using MuscleCuties.UI.Models.UI.Cycle;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UI.Services.Profile;
using MuscleCuties.UI.ViewModels.Cycle;
using MuscleCuties.UI.ViewModels.Dashboard;
using MuscleCuties.UI.ViewModels.Nutrition;
using MuscleCuties.UseCases.Features.Cycle.Contracts;
using MuscleCuties.UseCases.Features.Cycle.DailyLog;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using MuscleCuties.UseCases.Features.Cycle.PhaseEdit;
using MuscleCuties.UseCases.Features.Dashboard.CheckIn.Contracts;
using MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;
using MuscleCuties.UseCases.Features.Nutrition.Overview;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Recipes;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>P4 Today flow contracts: check-in, symptoms and Quick Add save through separate, safe writes.</summary>
public sealed class TodayFlowsWorkflowTests
{
    private static readonly DateTime Today = new(2026, 12, 18);

    [Fact]
    public async Task CheckInAndSymptomsSaveThroughSeparateWrites()
    {
        var checkIn = new FakeCheckIn();
        var cycleLog = new FakeDailyLog();
        var completed = 0;
        var checkInVm = new DailyCheckInViewModel(checkIn,
            () => { completed++; return Task.CompletedTask; });

        await checkInVm.CheckIfAlreadyCompletedAsync();
        checkInVm.EnergyLevel = 3;
        checkInVm.PlanningSleepQuality = 4;
        checkInVm.PlanningFatigue = 2;
        checkInVm.SelectMood(4);
        Assert.True(checkInVm.CanSubmit);

        await checkInVm.SubmitCommand.ExecuteAsync(null);

        var request = Assert.Single(checkIn.Submits);
        Assert.Equal(3, request.EnergyLevel);
        Assert.Equal(4, request.PlanningSleepQuality);
        Assert.Equal(2, request.PlanningFatigue);
        Assert.Equal(2, request.PlanningStress);
        Assert.Equal(1, completed);
        Assert.True(checkInVm.IsCompleted);
        Assert.Empty(cycleLog.Saves);

        using var cycle = CreateCycle(cycleLog);
        var targetDate = Today.AddDays(-1);
        cycle.OpenQuickLog(new CycleDayItem { Date = targetDate, Day = 17 });
        cycle.SelectFlowCommand.Execute(cycle.FlowOptions.Single(option => option.Intensity == FlowIntensityDto.Medium));
        cycle.ToggleSymptomCommand.Execute(cycle.SymptomOptions.Single(option => option.Type == SymptomTypeDto.Cramps));
        await cycle.SaveQuickLogCommand.ExecuteAsync(null);

        var symptomSave = Assert.Single(cycleLog.Saves);
        Assert.Equal(targetDate, symptomSave.Date);
        Assert.Equal(FlowIntensityDto.Medium, symptomSave.FlowIntensity);
        Assert.Contains(SymptomTypeDto.Cramps, symptomSave.Symptoms);
        Assert.Single(checkIn.Submits);
    }

    [Fact]
    public async Task LeavingTheCheckInAndCancelSymptomsWriteNothing()
    {
        var checkIn = new FakeCheckIn();
        var completed = 0;
        var checkInVm = new DailyCheckInViewModel(checkIn,
            () => { completed++; return Task.CompletedTask; });

        await checkInVm.CheckIfAlreadyCompletedAsync();
        checkInVm.EnergyLevel = 3;
        checkInVm.PlanningSleepQuality = 4;
        checkInVm.PlanningFatigue = 2;
        checkInVm.SelectMood(4);
        // The sheet closes without the view model; the next open still holds the answers and nothing was sent.
        await checkInVm.CheckIfAlreadyCompletedAsync();

        Assert.Empty(checkIn.Submits);
        Assert.Equal(0, completed);
        Assert.Equal(3, checkInVm.EnergyLevel);
        Assert.False(checkInVm.IsCompleted);

        var cycleLog = new FakeDailyLog();
        using var cycle = CreateCycle(cycleLog);
        cycle.OpenQuickLog(new CycleDayItem { Date = Today, Day = 18 });
        cycle.ToggleSymptomCommand.Execute(cycle.SymptomOptions.Single(option => option.Type == SymptomTypeDto.Cramps));
        cycle.SelectFlowCommand.Execute(cycle.FlowOptions.Single(option => option.Intensity == FlowIntensityDto.Light));
        cycle.CloseQuickLogSheetCommand.Execute(null);

        Assert.Empty(cycleLog.Saves);
        Assert.False(cycle.IsQuickLogSheetVisible);

        // Reopening starts from the stored day again, never from the cancelled draft.
        cycle.OpenQuickLog(new CycleDayItem { Date = Today, Day = 18 });
        Assert.DoesNotContain(cycle.SymptomOptions, option => option.IsSelected);
        Assert.DoesNotContain(cycle.FlowOptions, option => option.IsSelected);
    }

    [Fact]
    public void QuickLogRouteOpensTodayAfterAnotherDateWasSelected()
    {
        using var cycle = CreateCycle(new FakeDailyLog());
        cycle.OpenQuickLog(new CycleDayItem { Date = Today.AddDays(-9), Day = 9 });
        cycle.CloseQuickLogSheetCommand.Execute(null);

        cycle.OpenTodayQuickLog();

        Assert.Equal(Today, cycle.SelectedDate);
        Assert.True(cycle.IsQuickLogSheetVisible);
    }

    [Theory]
    [InlineData(false, false, "Profile_HealthSync_PermissionFailed")]
    [InlineData(true, false, "Profile_HealthSync_NoData")]
    [InlineData(true, true, "Profile_HealthSync_DataTomorrow")]
    public async Task ConnectingHealthWithoutDataKeepsTheCardAndSaysWhy(bool granted, bool hasToday, string message)
    {
        using var health = new HealthSyncService([new EmptyHealth(granted, hasToday)], new MemoryTokens());
        var vm = new DailyCheckInViewModel(new FakeCheckIn(), () => Task.CompletedTask, health, new DayChangeNotices());
        await vm.CheckIfAlreadyCompletedAsync();
        vm.ToggleHealthRationaleCommand.Execute(null);

        await vm.ConnectHealthCommand.ExecuteAsync(null);

        Assert.True(vm.ShowHealthRationale);
        Assert.True(vm.IsHealthRationaleOpen);
        Assert.Equal(message, vm.HealthMessage);
        Assert.Equal(hasToday, vm.IsHealthDataPending);
        Assert.Equal(hasToday, (await health.GetStatusAsync(1)).IsConnected);
    }

    private sealed class EmptyHealth(bool granted, bool hasToday)
        : IHealthDataProvider, IHealthAuthorizationProvider, IHealthDataProviderDiagnostics
    {
        public HealthDataSource Source => HealthDataSource.AppleHealth;
        public string DisplayName => "Apple Health";
        public string UnavailableMessage => string.Empty;
        public string EmptyDataMessage => string.Empty;
        public Task<bool> IsAvailableAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> RequestReadAuthorizationAsync(CancellationToken ct = default) => Task.FromResult(granted);
        public Task<HealthWeeklySummary?> ReadWeeklySummaryAsync(DateTime today, CancellationToken ct = default) =>
            Task.FromResult<HealthWeeklySummary?>(null);
        public Task<bool> HasTodayDataAsync(DateTime today, CancellationToken ct = default) => Task.FromResult(hasToday);
    }

    private sealed class MemoryTokens : ITokenStorage
    {
        private readonly Dictionary<string, string> _values = [];
        public Task<string?> GetAsync(string key) => Task.FromResult(_values.GetValueOrDefault(key));
        public Task SetAsync(string key, string value) { _values[key] = value; return Task.CompletedTask; }
        public void Remove(string key) => _values.Remove(key);
        public void RemoveAll() => _values.Clear();
    }

    [Fact]
    public async Task SavedCheckInAnswersAreReadOnly()
    {
        var checkIn = new FakeCheckIn
        {
            Status = new(true, string.Empty, string.Empty,
                new TodayReadinessCheckInDto("Available", 66.67m, "FeelingReady", 4, 3, 2, 2))
        };
        var vm = new DailyCheckInViewModel(checkIn, () => Task.CompletedTask);
        await vm.CheckIfAlreadyCompletedAsync();

        vm.SelectEnergy(1);
        vm.SelectSleepQuality(1);
        vm.SelectSoreness(5);
        vm.SelectMood(1);

        Assert.True(vm.IsCompleted);
        Assert.Equal(3, vm.EnergyLevel);
        Assert.Equal(4, vm.PlanningSleepQuality);
        Assert.Equal(2, vm.PlanningFatigue);
        Assert.Equal(2, vm.PlanningStress);
        Assert.Empty(checkIn.Submits);
    }

    [Fact]
    public async Task ReopeningCheckInKeepsDraftAndHidesGreeting()
    {
        var checkIn = new FakeCheckIn();
        var vm = new DailyCheckInViewModel(checkIn, () => Task.CompletedTask);

        await vm.CheckIfAlreadyCompletedAsync();
        Assert.True(vm.IsCheckInIntroVisible);
        vm.EnergyLevel = 3;
        vm.PlanningSleepQuality = 4;
        vm.PlanningFatigue = 2;
        vm.SelectMood(4);

        await vm.CheckIfAlreadyCompletedAsync();

        Assert.False(vm.IsCheckInIntroVisible);
        Assert.Equal(3, vm.EnergyLevel);
        Assert.Equal(4, vm.PlanningSleepQuality);
        Assert.Equal(2, vm.PlanningFatigue);
        Assert.Equal(4, vm.MoodLevel);
        Assert.Equal(2, vm.PlanningStress);

        // Without a health connection the manual answers remain the whole form. The offer is one line until she asks.
        vm.ShowHealthRationale = true;
        Assert.False(vm.IsHealthRationaleOpen);
        vm.ToggleHealthRationaleCommand.Execute(null);
        Assert.True(vm.IsHealthRationaleOpen);
        await vm.NotNowHealthCommand.ExecuteAsync(null);
        Assert.False(vm.ShowHealthRationale);
        Assert.False(vm.IsHealthRationaleOpen);
        Assert.True(vm.CanSubmit);
    }

    [Fact]
    public async Task QuickLogKeepsSavedSymptomsOutsideTheCompactGrid()
    {
        var cycleLog = new FakeDailyLog
        {
            Snapshot = new CycleDailyLogSnapshot(Today, false, FlowIntensityDto.Light,
                [SymptomTypeDto.MoodSwings])
        };
        using var cycle = CreateCycle(cycleLog);

        cycle.OpenQuickLog(new CycleDayItem { Date = Today, Day = 18 });
        Assert.DoesNotContain(cycle.SymptomOptions, option => option.Type == SymptomTypeDto.MoodSwings);
        cycle.ToggleSymptomCommand.Execute(cycle.SymptomOptions.Single(option => option.Type == SymptomTypeDto.Cramps));
        await cycle.SaveQuickLogCommand.ExecuteAsync(null);

        var save = Assert.Single(cycleLog.Saves);
        // No estimate for the day and no period start: the stored flow is left as it is, never sent as a new start.
        Assert.False(save.IsPeriodStart);
        Assert.Null(save.FlowIntensity);
        Assert.Contains(SymptomTypeDto.Cramps, save.Symptoms);
        Assert.Contains(SymptomTypeDto.MoodSwings, save.Symptoms);
        Assert.Equal(save.Symptoms.Count, save.Symptoms.Distinct().Count());
    }

    [Fact]
    public async Task QuickLogCanSaveAfterTheOnlySavedSymptomIsDeselected()
    {
        var cycleLog = new FakeDailyLog
        {
            Snapshot = new CycleDailyLogSnapshot(Today, false, null, [SymptomTypeDto.Headache])
        };
        using var cycle = CreateCycle(cycleLog);

        cycle.OpenQuickLog(new CycleDayItem { Date = Today, Day = 18 });
        cycle.ToggleSymptomCommand.Execute(cycle.SymptomOptions.Single(option => option.Type == SymptomTypeDto.Headache));
        Assert.True(cycle.SaveQuickLogCommand.CanExecute(null));
        await cycle.SaveQuickLogCommand.ExecuteAsync(null);

        Assert.Empty(Assert.Single(cycleLog.Saves).Symptoms);
    }

    [Fact]
    public async Task QuickAddIsIdempotentByRowIdAndUndoRemovesExactlyThatMeal()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var diary = new FakeDiary();
        diary.Recent.Add(new QuickFoodItemSnapshot("Egg toast", 310, "serving", 1, 310, 18, 30, 14, string.Empty));
        var overview = new FakeOverview(diary);
        using var vm = new NutritionViewModel(overview, new FakeSearch(), new RecipePortionUseCase(),
            dailyLogUseCase: diary);

        await vm.LoadDataCommand.ExecuteAsync(null);
        vm.OpenMealEntryCommand.Execute(null);
        for (var attempt = 0; attempt < 100 && vm.QuickMealCards.Count == 0; attempt++)
            await Task.Delay(10);

        // Nothing is chosen for her: several foods can go in one save, so each is her own tap.
        var card = Assert.Single(vm.QuickMealCards);
        Assert.False(card.IsSelected);
        Assert.False(vm.SaveQuickMealCommand.CanExecute(null));
        vm.SelectQuickMealCardCommand.Execute(card);
        Assert.True(card.IsSelected);
        Assert.True(vm.SaveQuickMealCommand.CanExecute(null));

        diary.FailNextSave = true;
        await vm.SaveQuickMealCommand.ExecuteAsync(null);

        Assert.Single(diary.SaveAttempts);
        Assert.Empty(diary.Items);
        // The sheet is gone; the note says what was not added and offers the same request again.
        Assert.False(vm.IsMealEntryModalVisible);
        Assert.True(vm.IsLoggedNoteVisible);
        Assert.Equal("Common_TryAgain", vm.LoggedNoteActionText);
        Assert.StartsWith("Nutrition_LoggedNote_FailedFormat:", vm.LoggedNoteText);
        Assert.Contains("Egg toast", vm.LoggedNoteText);

        await vm.UndoLoggedNoteCommand.ExecuteAsync(null);
        Assert.Equal("Nutrition_DayMenu_UndoLogged", vm.LoggedNoteActionText);

        Assert.Equal(2, diary.SaveAttempts.Count);
        Assert.Equal(diary.SaveAttempts[0].Item.Id, diary.SaveAttempts[1].Item.Id);
        Assert.NotEqual(Guid.Empty, diary.SaveAttempts[0].Item.Id);
        Assert.Equal(today, diary.SaveAttempts[0].Date);
        var saved = Assert.Single(diary.Items);
        Assert.Equal(diary.SaveAttempts[0].Item.Id, saved.Id);
        Assert.Equal("Egg toast", saved.Name);
        Assert.True(vm.IsLoggedNoteVisible);
        Assert.False(vm.IsMealEntryModalVisible);
        Assert.Equal(310f, vm.ConsumedCalories);
        // The note names what was logged and its calories; the screen reader says the same words.
        Assert.Contains("Egg toast", vm.LoggedNoteText);
        Assert.EndsWith(",310", vm.LoggedNoteText);

        await vm.UndoLoggedNoteCommand.ExecuteAsync(null);

        Assert.Equal(saved.Id, Assert.Single(diary.DeletedIds));
        Assert.Empty(diary.Items);
        Assert.False(vm.IsLoggedNoteVisible);
        Assert.Equal(0f, vm.ConsumedCalories);
    }

    [Fact]
    public async Task EveryFailedAddWaitsForOneTryAgainAndIsSavedOnce()
    {
        var diary = new FakeDiary();
        using var vm = await AddMealAsync(diary);
        await AddAsync(vm, diary, 0, fails: true);
        await AddAsync(vm, diary, 1, fails: true);
        Assert.Equal("Nutrition_LoggedNote_FailedFormat:Nutrition_LoggedNote_Meals:2", vm.LoggedNoteText);

        await vm.UndoLoggedNoteCommand.ExecuteAsync(null);

        Assert.Equal(4, diary.SaveAttempts.Count);
        Assert.Equal(diary.SaveAttempts.Take(2).Select(attempt => attempt.Item.Id), diary.SaveAttempts.Skip(2).Select(attempt => attempt.Item.Id));
        Assert.Equal(2, diary.Items.Select(item => item.Id).Distinct().Count());
        Assert.Equal(2, diary.Items.Count);
        Assert.Equal("Nutrition_DayMenu_UndoLogged", vm.LoggedNoteActionText);
        await vm.UndoLoggedNoteCommand.ExecuteAsync(null);
        Assert.False(vm.IsLoggedNoteVisible);
    }

    [Fact]
    public async Task ASuccessBetweenKeepsTheFailedAdd()
    {
        var diary = new FakeDiary();
        using var vm = await AddMealAsync(diary);
        await AddAsync(vm, diary, 0, fails: true);
        var failure = vm.LoggedNoteText;
        await AddAsync(vm, diary, 1, fails: false);
        Assert.StartsWith("Nutrition_LoggedNote_Format:", vm.LoggedNoteText);

        // The "logged" note goes by itself and the failure is named again.
        for (var attempt = 0; attempt < 100 && vm.LoggedNoteText != failure; attempt++)
            await Task.Delay(100);
        Assert.Equal(failure, vm.LoggedNoteText);
        Assert.Equal("Common_TryAgain", vm.LoggedNoteActionText);

        await vm.UndoLoggedNoteCommand.ExecuteAsync(null);
        Assert.Equal(2, diary.Items.Count);
        Assert.Equal(diary.SaveAttempts[0].Item.Id, diary.SaveAttempts[2].Item.Id);
    }

    [Fact]
    public async Task FailedAddsAreNotKeptForAnotherAccount()
    {
        var diary = new FakeDiary();
        using var vm = await AddMealAsync(diary);
        await AddAsync(vm, diary, 0, fails: true);

        vm.ResetForAccountChange();

        Assert.False(vm.IsLoggedNoteVisible);
        await vm.UndoLoggedNoteCommand.ExecuteAsync(null);
        Assert.Single(diary.SaveAttempts);
    }

    [Fact]
    public async Task ADismissedFailureIsForgottenAndNothingIsSent()
    {
        var diary = new FakeDiary();
        using var vm = await AddMealAsync(diary);
        await AddAsync(vm, diary, 0, fails: true);
        await AddAsync(vm, diary, 1, fails: true);
        Assert.True(vm.IsFailedNoteVisible);

        vm.DismissFailedLogsCommand.Execute(null);
        Assert.False(vm.IsLoggedNoteVisible);
        Assert.False(vm.IsFailedNoteVisible);
        await vm.UndoLoggedNoteCommand.ExecuteAsync(null);
        Assert.Equal(2, diary.SaveAttempts.Count);
        Assert.Empty(diary.Items);

        // Adding the food again by hand stores it once, and the old failure does not come back behind the new note.
        await AddAsync(vm, diary, 0, fails: false);
        Assert.True(vm.IsLoggedNoteVisible);
        Assert.False(vm.IsFailedNoteVisible);
        vm.DismissFailedLogsCommand.Execute(null);
        Assert.True(vm.IsLoggedNoteVisible);
        await vm.UndoLoggedNoteCommand.ExecuteAsync(null);
        Assert.False(vm.IsLoggedNoteVisible);
        Assert.Equal(3, diary.SaveAttempts.Count);

        // A later failure names only itself.
        await AddAsync(vm, diary, 1, fails: true);
        Assert.DoesNotContain("Nutrition_LoggedNote_Meals", vm.LoggedNoteText);
    }

    private static async Task<NutritionViewModel> AddMealAsync(FakeDiary diary)
    {
        var vm = new NutritionViewModel(new FakeOverview(diary), new FakeSearch(), new RecipePortionUseCase(), dailyLogUseCase: diary);
        await vm.LoadDataCommand.ExecuteAsync(null);
        return vm;
    }

    private static async Task AddAsync(NutritionViewModel vm, FakeDiary diary, int card, bool fails)
    {
        vm.OpenMealEntryCommand.Execute(null);
        vm.SelectQuickMealCardCommand.Execute(vm.CommonFoodCards[card]);
        diary.FailNextSave = fails;
        await vm.SaveQuickMealCommand.ExecuteAsync(null);
    }

    [Fact]
    public async Task SeveralFoodsAreSavedInOneGoInGramsToTheChosenMeal()
    {
        var diary = new FakeDiary { RecentHour = 18 };
        using var vm = new NutritionViewModel(new FakeOverview(diary), new FakeSearch(), new RecipePortionUseCase(),
            dailyLogUseCase: diary, clock: new EveningClock());
        await vm.LoadDataCommand.ExecuteAsync(null);
        vm.OpenMealEntryCommand.Execute(null);
        Assert.True(vm.IsEntryDinnerSelected);

        vm.SelectQuickMealCardCommand.Execute(vm.CommonFoodCards.First(card => card.FoodName == "Boiled egg"));
        vm.AddMealQuery = "chick";
        vm.SelectQuickMealCardCommand.Execute(vm.FoundFoodCards.First(card => card.FoodName == "Roast chicken breast"));
        Assert.Equal(["Roast chicken breast", "Boiled egg"], vm.PickedFoods.Select(food => food.Name));

        var chicken = vm.PickedFoods[0];
        Assert.Equal("100", chicken.AmountText);
        chicken.IncreaseCommand.Execute(null);
        Assert.Equal("110", chicken.AmountText);
        var calories = chicken.Calories;
        chicken.AmountText = "220";
        Assert.Equal(calories * 2, chicken.Calories, 2);
        chicken.AmountText = "";
        Assert.True(chicken.HasAmountError);
        Assert.False(vm.SaveQuickMealCommand.CanExecute(null));
        chicken.AmountText = "150,5";
        Assert.True(vm.SaveQuickMealCommand.CanExecute(null));

        var egg = vm.PickedFoods[1];
        egg.DecreaseCommand.Execute(null);
        Assert.Equal("50", egg.AmountText);
        egg.DecreaseCommand.Execute(null);
        Assert.Equal("50", egg.AmountText);

        vm.SelectEntryMealTypeCommand.Execute(MealType.Lunch);
        await vm.SaveQuickMealCommand.ExecuteAsync(null);

        Assert.Equal([150.5, 50], diary.Items.Select(item => item.ServingSize));
        Assert.All(diary.Items, item =>
        {
            Assert.Equal((MealType.Lunch, "g", 1d), (item.MealType, item.ServingUnit, item.ServingsCount));
            Assert.NotNull(item.CatalogFoodSeedCode);
        });

        Assert.Equal($"Nutrition_LoggedNote_Format:Nutrition_LoggedNote_Foods:2,{diary.Items.Sum(item => item.Calories):0}", vm.LoggedNoteText);
        Assert.Equal(diary.Items.Sum(item => item.Calories), vm.ConsumedCalories, 1);

        await vm.UndoLoggedNoteCommand.ExecuteAsync(null);
        Assert.Empty(diary.Items);
        Assert.Equal(0f, vm.ConsumedCalories);
    }

    [Fact]
    public async Task DiaryRowsShowTheKitchenNameAndTheRealAmountAndAWeekIsOneSwipe()
    {
        var chicken = CatalogFoodSearch.Search("chicken breast", 1)[0];
        var diary = new FakeDiary();
        LoggedFoodItemDto Entry(string name, double size, string unit, double count, string? code) =>
            new(Guid.NewGuid(), Guid.Empty, MealType.Lunch, name, size, unit, count, 120, 22, 0, 3, DateTime.UtcNow, [], CatalogFoodSeedCode: code);
        diary.Items.Add(Entry("Chicken, 100 g", 100, "g", 1, chicken.SeedCode));
        diary.Items.Add(Entry("Grandma soup", 1, "serving", 2, null));
        using var vm = new FoodLogViewModel(diary, new RecipePortionUseCase(), new WaterQuickAddDefaults([250]));
        await vm.InitializeAsync();

        Assert.Equal([PlanFoodLookup.KitchenName(chicken), "Grandma soup"], vm.LunchSection.Items.Select(item => item.DisplayName));
        Assert.Contains("100", vm.LunchSection.Items[0].AmountText);
        Assert.Equal("Nutrition_FoodLog_ServingsFormat:2", vm.LunchSection.Items[1].AmountText);
        Assert.Empty(vm.LunchSection.IngredientsText);

        var today = vm.SelectedDate;
        await vm.PreviousWeekCommand.ExecuteAsync(null);
        Assert.Equal(today.AddDays(-7), vm.SelectedDate);
        Assert.True(Assert.Single(vm.DateStripDays, day => day.IsSelected).Date == vm.SelectedDate);
        await vm.NextWeekCommand.ExecuteAsync(null);
        Assert.Equal(today, vm.SelectedDate);
    }

    [Fact]
    public async Task TheDiarySheetBarNamesTheFormThatIsOpen()
    {
        using var vm = new FoodLogViewModel(new FakeDiary(), new RecipePortionUseCase(), new WaterQuickAddDefaults([250]));
        await vm.OpenAddFoodCommand.ExecuteAsync(MealType.Breakfast);
        var raised = 0;
        vm.PropertyChanged += (_, change) => raised += change.PropertyName == nameof(vm.EditModalTitle) ? 1 : 0;
        Assert.Equal("Nutrition_FoodLog_LogEntryTitle", vm.EditModalTitle);

        vm.IsQuickAddCaloriesVisible = true;
        Assert.Equal("Nutrition_QuickAdd_Title", vm.EditModalTitle);
        vm.IsQuickAddCaloriesVisible = false;
        vm.IsBarcodeScannerVisible = true;
        Assert.Equal("Nutrition_FoodLog_ManualBarcodeLookup", vm.EditModalTitle);
        vm.IsBarcodeScannerVisible = false;
        vm.IsRecipeBuilderVisible = true;
        Assert.Equal("Nutrition_Recipe_Title", vm.EditModalTitle);
        vm.IsRecipeBuilderVisible = false;
        Assert.Equal("Nutrition_FoodLog_LogEntryTitle", vm.EditModalTitle);
        Assert.Equal(6, raised);
    }

    [Fact]
    public async Task TheManualFormIsNamedApartFromTheChooser()
    {
        using var vm = new FoodLogViewModel(new FakeDiary(), new RecipePortionUseCase(), new WaterQuickAddDefaults([250]));
        await vm.OpenAddFoodCommand.ExecuteAsync(MealType.Breakfast);
        Assert.Equal("Nutrition_FoodLog_LogEntryTitle", vm.EditModalTitle);

        vm.UseManualFoodCommand.Execute(null);

        Assert.Equal("Nutrition_FoodLog_AddFoodManually", vm.EditModalTitle);
    }

    [Fact]
    public async Task TheSheetClosesBeforeTheSaveEndsAndUndoWaitsForIt()
    {
        var diary = new FakeDiary { SaveGate = new() };
        using var vm = new NutritionViewModel(new FakeOverview(diary), new FakeSearch(), new RecipePortionUseCase(),
            dailyLogUseCase: diary);
        await vm.LoadDataCommand.ExecuteAsync(null);
        vm.OpenMealEntryCommand.Execute(null);
        vm.SelectQuickMealCardCommand.Execute(vm.CommonFoodCards[0]);

        var save = vm.SaveQuickMealCommand.ExecuteAsync(null);

        Assert.False(vm.IsMealEntryModalVisible);
        Assert.True(vm.IsLoggedNoteVisible);
        Assert.Empty(vm.PickedFoods);
        Assert.Empty(diary.Items);

        var undo = vm.UndoLoggedNoteCommand.ExecuteAsync(null);
        diary.SaveGate.SetResult();
        await save;
        await undo;
        Assert.Single(diary.DeletedIds);
        Assert.Empty(diary.Items);
        Assert.False(vm.IsLoggedNoteVisible);
        Assert.Equal(0f, vm.ConsumedCalories);
    }

    [Fact]
    public async Task APreparedSheetOpensWithoutAskingTheServerAgain()
    {
        var diary = new FakeDiary { RecentHour = 18 };
        diary.Recent.Add(new QuickFoodItemSnapshot("Soup", 1, "serving", 1, 200, 9, 20, 6, string.Empty));
        using var vm = new NutritionViewModel(new FakeOverview(diary), new FakeSearch(), new RecipePortionUseCase(),
            dailyLogUseCase: diary, clock: new EveningClock());

        await vm.PrepareAddMealAsync();
        var cards = vm.CommonFoodCards;
        vm.OpenMealEntryCommand.Execute(null);

        Assert.Equal(1, diary.RecentReads);
        Assert.Single(vm.QuickMealCards);
        Assert.Same(cards, vm.CommonFoodCards);

        // A saved food changes what is recent, so the next opening reads once more.
        vm.SelectQuickMealCardCommand.Execute(vm.QuickMealCards[0]);
        await vm.SaveQuickMealCommand.ExecuteAsync(null);
        vm.OpenMealEntryCommand.Execute(null);
        Assert.Equal(2, diary.RecentReads);
        Assert.False(vm.HasPickedFood);
    }

    [Fact]
    public async Task FailedDiaryLoadShowsUnknownValuesOneErrorAndNoDayActions()
    {
        var diary = new FakeDiary { FailRead = true };
        using var vm = new FoodLogViewModel(diary, new RecipePortionUseCase(), new WaterQuickAddDefaults([250]));

        await vm.InitializeAsync();

        Assert.True(vm.IsLoadError);
        Assert.False(vm.IsStatusVisible);
        foreach (var text in new[] { vm.CaloriesSummaryText, vm.ProteinSummaryText, vm.CarbsSummaryText, vm.FatSummaryText, vm.DiaryMacrosAccessibilityText })
            Assert.DoesNotContain(text, char.IsDigit);
        Assert.Empty(vm.VisibleMealSections);
        Assert.False(vm.CopyYesterdayDiaryCommand.CanExecute(null));
        Assert.False(vm.OpenAddFoodCommand.CanExecute(MealType.Lunch));
        Assert.False(vm.OpenBreakdownCommand.CanExecute(null));
        vm.NotesText = "typed after the failure";
        Assert.False(vm.CanSaveNotes);

        diary.FailRead = false;
        await vm.RetryLoadCommand.ExecuteAsync(null);

        // A day with nothing logged is a real zero, not an unknown.
        Assert.False(vm.IsLoadError);
        Assert.Equal("0 / 100\u00A0g", vm.ProteinSummaryText);
        Assert.Contains("0", vm.CaloriesSummaryText);
        Assert.NotEmpty(vm.VisibleMealSections);
        Assert.True(vm.CopyYesterdayDiaryCommand.CanExecute(null));
        Assert.True(vm.OpenAddFoodCommand.CanExecute(MealType.Lunch));
        Assert.True(vm.OpenBreakdownCommand.CanExecute(null));
    }

    [Fact]
    public async Task AddMealFallsBackToOtherMealsAndSavesToTheCurrentOne()
    {
        var diary = new FakeDiary { RecentHour = 18 };
        var earlier = new LoggedFoodItemDto(Guid.NewGuid(), Guid.Empty, MealType.Breakfast, "Oats", 1, "serving", 1,
            150, 5, 27, 3, DateTime.UtcNow, []);
        diary.Items.Add(earlier);
        diary.OtherMeals.Add(new QuickFoodItemSnapshot("Oats", 1, "serving", 1, 150, 5, 27, 3, string.Empty));
        using var vm = new NutritionViewModel(new FakeOverview(diary), new FakeSearch(), new RecipePortionUseCase(),
            dailyLogUseCase: diary, clock: new EveningClock());

        await vm.LoadDataCommand.ExecuteAsync(null);
        vm.OpenMealEntryCommand.Execute(null);
        await vm.LoadQuickMealCardsAsync();

        Assert.Equal("Oats", Assert.Single(vm.QuickMealCards).Name);
        Assert.True(vm.HasQuickMealHeading);

        vm.SelectQuickMealCardCommand.Execute(vm.QuickMealCards[0]);
        await vm.SaveQuickMealCommand.ExecuteAsync(null);

        var saved = Assert.Single(diary.SaveAttempts).Item;
        Assert.Equal(MealType.Dinner, saved.MealType);
        await vm.UndoLoggedNoteCommand.ExecuteAsync(null);
        Assert.Equal(saved.Id, Assert.Single(diary.DeletedIds));
        Assert.Equal(earlier.Id, Assert.Single(diary.Items).Id);
    }

    [Fact]
    public async Task AddMealKeepsToTheCurrentMealWhenItHasRecentFoods()
    {
        var diary = new FakeDiary { RecentHour = 18 };
        diary.Recent.Add(new QuickFoodItemSnapshot("Soup", 1, "serving", 1, 200, 9, 20, 6, string.Empty));
        diary.OtherMeals.Add(new QuickFoodItemSnapshot("Oats", 1, "serving", 1, 150, 5, 27, 3, string.Empty));
        using var vm = new NutritionViewModel(new FakeOverview(diary), new FakeSearch(), new RecipePortionUseCase(),
            dailyLogUseCase: diary, clock: new EveningClock());

        await vm.LoadQuickMealCardsAsync();

        Assert.Equal("Soup", Assert.Single(vm.QuickMealCards).Name);
        Assert.False(vm.HasQuickMealHeading);
    }

    [Fact]
    public async Task AddMealCardKeepsTheCatalogFoodBehindItAndFallsBackToTheLetter()
    {
        const string seedCode = "urn:musclecuties:seed:v1:13beb208-be92-4686-9ace-babebc89f014";
        var diary = new FakeDiary { RecentHour = 18 };
        diary.Recent.Add(new QuickFoodItemSnapshot("Carrot, raw", 100, "g", 1, 41, 1, 10, 0, string.Empty,
            CatalogFoodSeedCode: seedCode));
        diary.Recent.Add(new QuickFoodItemSnapshot("Soup", 1, "serving", 1, 200, 9, 20, 6, string.Empty));
        using var vm = new NutritionViewModel(new FakeOverview(diary), new FakeSearch(), new RecipePortionUseCase(),
            dailyLogUseCase: diary, clock: new EveningClock());

        await vm.LoadQuickMealCardsAsync();

        Assert.Equal([seedCode, null], vm.QuickMealCards.Select(card => card.CatalogFoodSeedCode));
        var soup = vm.QuickMealCards[1];
        Assert.Equal(FoodTileArt.Bowl, soup.Picture);
    }

    private sealed class EveningClock : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() =>
            new(DateTime.SpecifyKind(DateTime.Today.AddHours(18), DateTimeKind.Unspecified), TimeSpan.Zero);
    }

    [Fact]
    public async Task EmptyAddMealOffersTheDiaryEntryAndClosesTheSheet()
    {
        var routes = new List<string>();
        var diary = new FakeDiary();
        using var vm = new NutritionViewModel(new FakeOverview(diary), new FakeSearch(), new RecipePortionUseCase(),
            navigateAsync: route => { routes.Add(route); return Task.CompletedTask; }, dailyLogUseCase: diary);

        await vm.LoadDataCommand.ExecuteAsync(null);
        vm.OpenMealEntryCommand.Execute(null);
        Assert.False(vm.HasQuickMealCards);

        await vm.AddMealInDiaryCommand.ExecuteAsync(null);

        Assert.False(vm.IsMealEntryModalVisible);
        var route = Assert.Single(routes);
        Assert.StartsWith(NutritionNavigation.FoodLogRoute + "?", route, StringComparison.Ordinal);
        var query = route[(route.IndexOf('?') + 1)..].Split('=');
        Assert.True(NutritionNavigation.TryReadAddFood(
            new Dictionary<string, object> { [query[0]] = query[1] }, out var mealType));
        Assert.True(Enum.IsDefined(mealType));
    }

    [Fact]
    public async Task MissingAndExceededTargetsRenderWithoutAPercentage()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var diary = new FakeDiary();
        diary.Items.Add(new LoggedFoodItemDto(Guid.NewGuid(), Guid.NewGuid(), MealType.Lunch, "Synthetic plate",
            1, "serving", 1, 2500, 120, 260, 80, DateTime.UtcNow, []));
        var overview = new FakeOverview(diary) { TargetCalories = 2000, TargetProtein = 100 };
        using var vm = new NutritionViewModel(overview, new FakeSearch(), new RecipePortionUseCase(),
            dailyLogUseCase: diary);

        await vm.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(string.Empty, vm.CaloriesPercentText);
        Assert.Equal(string.Empty, vm.ProteinPercentText);
        Assert.Contains("500", vm.CaloriesLeftText);
        Assert.DoesNotContain("%", vm.CaloriesLeftText);
        Assert.Contains("2,000", vm.CaloriesRingAccessibilityText);

        overview.ConsumedCaloriesOverride = 1200;
        diary.Items.Clear();
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.EndsWith(":60", vm.CaloriesPercentText);
        Assert.Equal(string.Empty, vm.ProteinPercentText);
        Assert.Contains("800", vm.CaloriesLeftText);

        overview.TargetCalories = 0;
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(string.Empty, vm.CaloriesPercentText);
        Assert.Equal(string.Empty, vm.CaloriesLeftText);
        Assert.DoesNotContain("%", vm.CaloriesRingAccessibilityText);
        Assert.DoesNotContain("Percent", vm.MacrosAccessibilityText);

        var log = new FoodLogViewModel(diary, new RecipePortionUseCase(), new WaterQuickAddDefaults([250]));
        await log.InitializeAsync();
        log.TotalCalories = 2500;
        log.TargetCalories = 2000;
        Assert.Equal(string.Empty, log.CaloriesPercentText);
        log.TargetCalories = 0;
        Assert.Equal(string.Empty, log.CaloriesPercentText);
        Assert.DoesNotContain("%", log.CaloriesSummaryText);
        Assert.Contains("/ 100\u00A0g", log.ProteinSummaryText);
    }

    [Fact]
    public async Task WaterCorrectionRetryReusesTheSameOperationId()
    {
        var diary = new FakeDiary();
        var account = Guid.NewGuid();
        var hydration = new FakeHydrationClient(account);
        using var vm = new FoodLogViewModel(diary, new RecipePortionUseCase(), new WaterQuickAddDefaults([250]),
            hydrationClient: hydration);

        await vm.InitializeAsync();
        Assert.True(vm.CanChangeHydration);
        vm.SelectedHydrationEntry = Assert.Single(vm.HydrationEntries);
        vm.HydrationEntryAmount = "300";

        await vm.CorrectHydrationEntryCommand.ExecuteAsync(null);
        Assert.True(vm.HasHydrationRetry);
        Assert.Single(hydration.Attempts);
        Assert.Equal(0, hydration.AppliedCount);

        await vm.RetryHydrationCommand.ExecuteAsync(null);
        Assert.Equal(2, hydration.Attempts.Count);
        Assert.Equal(hydration.Attempts[0].OperationId, hydration.Attempts[1].OperationId);
        Assert.NotEqual(Guid.Empty, hydration.Attempts[0].OperationId);
        Assert.Equal(HydrationIntakeChange.Correct, hydration.Attempts[0].Change);
        Assert.Equal(hydration.Attempts[0].EntryId, hydration.Attempts[1].EntryId);
        Assert.Equal(300, hydration.Attempts[1].Millilitres);
        Assert.Equal(1, hydration.AppliedCount);
        Assert.Equal(300, Assert.Single(vm.HydrationEntries).Millilitres);
        Assert.False(vm.HasHydrationRetry);
    }

    private static CycleViewModel CreateCycle(FakeDailyLog dailyLog) =>
        new(new NullCycleOverview(), new CyclePhaseProjectionUseCase(), dailyLog, new FakePhaseEdit(),
            new NoopRefresh(), new UnusedDashboard(), currentDateProvider: () => Today);

    private sealed class FakeCheckIn : IDailyCheckInUseCase
    {
        public DailyCheckInPresentationSettings PresentationSettings { get; } = new(true, true);
        public DailyCheckInStatusResponse Status { get; set; } = new(false, string.Empty, string.Empty);
        public List<SubmitDailyCheckInRequest> Submits { get; } = [];

        public Task<DailyCheckInStatusResponse> GetStatusAsync(DailyCheckInStatusRequest request,
            CancellationToken ct = default) => Task.FromResult(Status);

        public Task<SubmitDailyCheckInResponse> SubmitAsync(SubmitDailyCheckInRequest request,
            CancellationToken ct = default)
        {
            Submits.Add(request);
            return Task.FromResult(new SubmitDailyCheckInResponse(75, "FeelingReady", "Ready today", false,
                new TodayReadinessCheckInDto("Available", 75m, "FeelingReady", request.PlanningSleepQuality,
                    request.EnergyLevel, request.PlanningStress, request.PlanningFatigue)));
        }
    }

    private sealed class FakeDailyLog : ICycleDailyLogUseCase
    {
        public CycleDailyLogSnapshot? Snapshot { get; set; }
        public List<CycleDailyLogRequest> Saves { get; } = [];

        public Task<CycleDailyLogSnapshot?> LoadAsync(DateTime date, CancellationToken cancellationToken = default) =>
            Task.FromResult(Snapshot);

        public Task<bool> SaveAsync(CycleDailyLogRequest request, CancellationToken cancellationToken = default)
        {
            Saves.Add(request);
            return Task.FromResult(true);
        }
    }

    private sealed class NullCycleOverview : ICycleOverviewUseCase
    {
        public Task<CycleOverviewSnapshot?> LoadAsync(DateTime rangeStart, DateTime rangeEnd,
            CancellationToken cancellationToken = default) => Task.FromResult<CycleOverviewSnapshot?>(null);
    }

    private sealed class FakePhaseEdit : ICyclePhaseEditUseCase
    {
        public Task<CyclePhaseEditResult> RemoveStartAsync(DateTime date, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<CyclePhaseEditResult> SaveAsync(CyclePhaseEditRequest request,
            CancellationToken cancellationToken = default) => Task.FromResult(CyclePhaseEditResult.Saved);
    }

    private sealed class NoopRefresh : IProfileRefreshNotifier
    {
        public void InvalidateAll() { }
        public void InvalidateWorkoutAndDashboard() { }
        public void InvalidateDashboard() { }
    }

    private sealed class UnusedDashboard : IDashboardOverviewUseCase
    {
        public Task<DashboardOverviewResponse> LoadAsync(DashboardOverviewRequest request,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<DashboardCalendarResponse> LoadCalendarAsync(DashboardCalendarRequest request,
            CancellationToken ct = default) => throw new NotSupportedException();
    }

    internal sealed record SaveAttempt(DateOnly Date, LoggedFoodItemDto Item);

    internal sealed class FakeDiary : INutritionDailyLogUseCase
    {
        public bool FailNextSave { get; set; }
        public TaskCompletionSource? SaveGate { get; init; }
        public bool FailRead { get; set; }
        public TaskCompletionSource? RecentGate { get; init; }
        public TaskCompletionSource<DailyNutritionLogSnapshot>? DayGate { get; set; }
        /// <summary>The hour the recent foods belong to; the real one by default.</summary>
        public int? RecentHour { get; init; }
        public int RecentReads { get; private set; }
        public List<QuickFoodItemSnapshot> Recent { get; } = [];
        public List<QuickFoodItemSnapshot> OtherMeals { get; } = [];
        public List<SaveAttempt> SaveAttempts { get; } = [];
        public List<LoggedFoodItemDto> Items { get; } = [];
        public List<Guid> DeletedIds { get; } = [];

        public async Task SaveFoodItemAsync(DateOnly date, LoggedFoodItemDto item, bool requireExisting = false,
            CancellationToken cancellationToken = default)
        {
            SaveAttempts.Add(new SaveAttempt(date, item));
            if (SaveGate is not null) await SaveGate.Task;
            if (FailNextSave)
            {
                FailNextSave = false;
                throw new IOException("Synthetic lost acknowledgment");
            }

            if (Items.All(saved => saved.Id != item.Id))
                Items.Add(item);
        }

        public Task DeleteFoodItemAsync(Guid itemId, CancellationToken cancellationToken = default)
        {
            DeletedIds.Add(itemId);
            Items.RemoveAll(item => item.Id == itemId);
            return Task.CompletedTask;
        }

        public async Task<IReadOnlyList<LoggedFoodItemDto>> GetRecentFoodsAsync(DateOnly date, CancellationToken cancellationToken = default)
        {
            RecentReads++;
            if (RecentGate is not null) await RecentGate.Task;
            var current = (RecentHour ?? DateTime.Now.Hour) switch
            {
                >= 11 and < 15 => MealType.Lunch,
                >= 15 and < 17 => MealType.Snack,
                >= 17 and < 22 => MealType.Dinner,
                _ => MealType.Breakfast
            };
            var other = current == MealType.Lunch ? MealType.Dinner : MealType.Lunch;
            return [.. Recent.Select(food => Entry(food, current)), .. OtherMeals.Select(food => Entry(food, other))];

            // A stored entry keeps its id from one read to the next.
            static LoggedFoodItemDto Entry(QuickFoodItemSnapshot food, MealType meal) =>
                new(new Guid(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(food.Name + meal))[..16]), Guid.Empty, meal, food.Name, food.ServingSize, food.ServingUnit, food.ServingsCount,
                    food.Calories, food.Protein, food.Carbs, food.Fat, default, [], CatalogFoodSeedCode: food.CatalogFoodSeedCode);
        }

        public Task<IReadOnlyList<QuickFoodItemSnapshot>> GetRecentIngredientsAsync(DateOnly date, MealType? mealType,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<QuickFoodItemSnapshot>>(
                mealType is null ? [.. Recent, .. OtherMeals] : Recent);

        public Task<DailyNutritionLogSnapshot> GetLogForDateAsync(DateOnly date, CancellationToken cancellationToken = default) =>
            DayGate is { } gate ? gate.Task :
            FailRead ? Task.FromException<DailyNutritionLogSnapshot>(new IOException("Synthetic read failure")) :
            Task.FromResult(new DailyNutritionLogSnapshot(Guid.NewGuid(), date, 0, 2000, 100, 200, 50,
                Items.Sum(item => item.Calories), Items.Sum(item => item.Protein), Items.Sum(item => item.Carbs),
                Items.Sum(item => item.Fat), null, default, default, Items));

        public Task<LoggedFoodItemDto?> GetFoodItemAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Items.FirstOrDefault(item => item.Id == id));
        public Task BatchSaveFoodItemsAsync(DateOnly date, IReadOnlyList<LoggedFoodItemDto> items,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<int> CopyPreviousMealAsync(DateOnly sourceDate, DateOnly targetDate, MealType mealType,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<int> CopyEntireDayAsync(DateOnly sourceDate, DateOnly targetDate,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ReLogFoodAsync(DateOnly date, MealType mealType, QuickFoodItemSnapshot quickItem,
            LoggedFoodItemDto draft, CancellationToken cancellationToken = default) =>
            SaveFoodItemAsync(date, draft, false, cancellationToken);
        public Task UpdateWaterIntakeAsync(DateOnly date, int waterIntakeMl, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task UpdateNotesAsync(DateOnly date, string? notes, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<QuickFoodItemSnapshot>> GetRecentAcceptedSuggestionsAsync(DateOnly date,
            MealType mealType, MuscleCuties.Core.Models.Enums.Cycle.CyclePhase phase,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<MuscleCuties.Core.Models.Enums.Cycle.CyclePhase> GetPhaseForDateAsync(DateOnly date,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<FastLookupFoodItemDto>> SearchLocalFoodsAsync(string query, int maxResults = 12,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<FastLookupFoodItemDto>> SearchOnlineFoodsAsync(string query, int maxResults = 12,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public GenericFoodSearchQueryValidationDto ValidateOnlineFoodSearchQuery(string? query) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task A_logged_meal_is_edited_in_the_app_language_and_deleted_whole_from_the_diary()
    {
        var culture = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("ru-RU");
            var lettuce = MuscleCuties.Core.Domain.Nutrition.Planning.MealPlanCatalog.EmbeddedFoods.First(food => food.Slug == "lettuce_romaine");
            var dish = MuscleCuties.Core.Domain.Nutrition.Planning.MealPlanCatalog.Embedded.Recipes[0];
            var diary = new FakeDiary();
            var notices = new DayChangeNotices();
            var overview = new FakeOverview(diary)
            {
                Ingredients = [new MealIngredientInputDto(7, lettuce.Name, 30, 30, "g", 17, 1, 3, 0, string.Empty)]
            };
            using var vm = new FoodLogViewModel(diary, new RecipePortionUseCase(), new WaterQuickAddDefaults([250]),
                overviewUseCase: overview, changeNotifier: notices, userIdProvider: notices);
            var mealId = Guid.NewGuid();
            await vm.OpenEditFoodAsync(new FoodLogEntry(mealId, Guid.Empty, MealType.Breakfast, dish.Name, 30, "g", 1, 5, 0, 1, 0,
                DateTime.Today.AddHours(9)) { LoggedMealId = 12 });

            Assert.Equal(LoggedMealName.Display(dish.Name), vm.EditingMealName);
            var row = Assert.Single(vm.EditingIngredients);
            Assert.Equal(PlanFoodLookup.KitchenName(lettuce), row.DisplayName);
            Assert.DoesNotContain("Lettuce", row.DisplayName, StringComparison.Ordinal);
            Assert.Equal(lettuce.Name, row.Name);

            Assert.True(vm.CanDeleteEditingFood);
            await vm.DeleteFoodItemCommand.ExecuteAsync(null);
            Assert.Empty(overview.DeletedMeals);

            MuscleCuties.UI.ViewModels.Nutrition.Shell.Accepts.Value = true;
            await vm.DeleteFoodItemCommand.ExecuteAsync(null);
            Assert.Equal(mealId, Assert.Single(overview.DeletedMeals));
            Assert.Empty(diary.DeletedIds);
            Assert.False(vm.IsEditModalVisible);
            Assert.Equal(DateOnly.FromDateTime(DateTime.Today), Assert.Single(notices.Days));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = culture;
        }
    }

    /// <summary>Records the days the diary announced as changed.</summary>
    private sealed class DayChangeNotices : INutritionChangeNotifier, ICurrentProfileUserIdProvider
    {
        public event EventHandler<NutritionChangedEventArgs>? NutritionChanged;
        public List<DateOnly> Days { get; } = [];
        public void NotifyNutritionChanged(int userId, DateOnly date)
        {
            Days.Add(date);
            NutritionChanged?.Invoke(this, new NutritionChangedEventArgs(userId, date));
        }
        public Task<int> GetCurrentUserIdAsync(CancellationToken cancellationToken = default) => Task.FromResult(1);
    }

    internal sealed class FakeOverview(FakeDiary diary) : INutritionOverviewUseCase
    {
        public float TargetCalories { get; set; } = 2000;
        public float TargetProtein { get; set; } = 100;
        public float? ConsumedCaloriesOverride { get; set; }

        public Task<NutritionOverviewResponse> GetOverviewAsync(NutritionOverviewRequest request,
            CancellationToken cancellationToken = default)
        {
            var calories = ConsumedCaloriesOverride ?? (float)diary.Items.Sum(item => item.Calories);
            var protein = (float)diary.Items.Sum(item => item.Protein);
            var carbs = (float)diary.Items.Sum(item => item.Carbs);
            var fat = (float)diary.Items.Sum(item => item.Fat);
            return Task.FromResult(new NutritionOverviewResponse(
                new NutritionTargetMacrosDto(TargetCalories, TargetProtein, 200, 50),
                new NutritionConsumedMacrosDto(calories, protein, carbs, fat),
                "Unknown", string.Empty, string.Empty, string.Empty, [], [], "Savoury"));
        }

        public Task<NutritionTargetMacrosDto> GetPlanTargetsAsync(string preference, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public List<LogMealRequest> LoggedMeals { get; } = [];
        public Task LogMealAsync(LogMealRequest request, CancellationToken cancellationToken = default)
        {
            LoggedMeals.Add(request);
            return Task.CompletedTask;
        }
        public List<Guid> DeletedMeals { get; } = [];
        public IReadOnlyList<MealIngredientInputDto> Ingredients { get; set; } = [];
        public Task DeleteMealAsync(Guid requestId, CancellationToken cancellationToken = default)
        {
            DeletedMeals.Add(requestId);
            return Task.CompletedTask;
        }
        public Task UpdateMealAsync(UpdateMealRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<MealIngredientInputDto>> GetMealIngredientsAsync(int mealId,
            CancellationToken cancellationToken = default) => Task.FromResult(Ingredients);
        public List<CreateCustomFoodRequest> KeptFoods { get; } = [];
        public bool FailKeepingFoods { get; set; }
        public Task<CustomFoodResultDto> CreateCustomFoodAsync(CreateCustomFoodRequest request, CancellationToken cancellationToken = default)
        {
            KeptFoods.Add(request);
            return FailKeepingFoods
                ? Task.FromException<CustomFoodResultDto>(new IOException("Synthetic failure"))
                : Task.FromResult(new CustomFoodResultDto(70 + KeptFoods.Count, request.Name, 0, 0, 0, 0, "", null, null, null, ""));
        }
        public Task<IReadOnlyList<MealSuggestionDto>> GetMealSuggestionsAsync(string mealType, string preference,
            IReadOnlySet<string>? exclude, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<DayMealPlanItemDto>> GetDayMealPlanAsync(string preference,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DayMealPlanItemDto> RefreshDayMealAsync(DayMealPlanItemDto item, string preference,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task EnsureReferenceDataReadyAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    internal sealed class FakeSearch : IFoodCatalogSearchUseCase
    {
        public Task<FoodCatalogSearchResponse> SearchAsync(FoodCatalogSearchRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    internal sealed class FakeHydrationClient : HydrationClient
    {
        private readonly Guid _account;
        private readonly Guid _entryId = Guid.NewGuid();
        private readonly DateOnly _date = DateOnly.FromDateTime(DateTime.Today);
        private bool _failNext = true;
        public List<(Guid OperationId, Guid EntryId, HydrationIntakeChange Change, int Millilitres)> Attempts { get; } = [];
        public int AppliedCount { get; private set; }
        private int _millilitres = 500;

        public FakeHydrationClient(Guid account) : base(null!, null!) => _account = account;

        public override Task<Guid> RequireAccountAsync(CancellationToken ct) => Task.FromResult(_account);

        public override Task CheckAccountAsync(Guid accountId, CancellationToken ct)
        {
            if (accountId != _account) throw new UnauthorizedAccessException();
            return Task.CompletedTask;
        }

        public override Task<HydrationDay> ReadDayAsync(DateOnly date, CancellationToken ct) =>
            Task.FromResult(Day(_millilitres));

        public override Task<HydrationDay> ChangeDayAsync(HydrationDay day, Guid operationId, Guid entryId,
            HydrationIntakeChange change, int millilitres, CancellationToken ct)
        {
            Attempts.Add((operationId, entryId, change, millilitres));
            if (_failNext)
            {
                _failNext = false;
                return Task.FromException<HydrationDay>(new HttpRequestException("Synthetic lost acknowledgment"));
            }

            AppliedCount++;
            _millilitres = millilitres;
            return Task.FromResult(Day(_millilitres));
        }

        private HydrationDay Day(int millilitres) =>
            new(_account, _date, millilitres, [new HydrationEntry(_entryId, millilitres, 1)], "v1");
    }
}
