using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.Navigation;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>Quick Add from Today: the B28 food cards, a save of the picked foods keyed by their ids, and Undo from the note on the page.</summary>
public partial class NutritionViewModel
{
    private const int MaximumQuickMealCards = 4;
    private readonly INutritionDailyLogUseCase? _dailyLogUseCase;
    private readonly TimeProvider _clock;
    private static readonly TimeSpan QuickMealsStayFresh = TimeSpan.FromMinutes(10);
    private Task? _quickMealLoad;
    private (MealType Meal, DateTimeOffset At)? _quickMealsLoaded;

    [ObservableProperty] private ObservableCollection<QuickMealCardItem> _quickMealCards = new();
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQuickMealHeading))]
    private string _quickMealHeading = string.Empty;

    /// <summary>True when the Add meal sheet has at least one food card.</summary>
    public bool HasQuickMealCards => QuickMealCards.Count > 0;
    /// <summary>True when the sheet says that its recent foods come from other meals.</summary>
    public bool HasQuickMealHeading => !string.IsNullOrEmpty(QuickMealHeading);

    /// <summary>Adds the food to the meal, or takes it out when it is already in.</summary>
    public RelayCommand<QuickMealCardItem> SelectQuickMealCardCommand { get; private set; } = null!;
    /// <summary>Takes a food out of the meal.</summary>
    public RelayCommand<PickedFoodItem> RemovePickedFoodCommand { get; private set; } = null!;
    /// <summary>Saves the picked foods to the chosen meal.</summary>
    public AsyncRelayCommand SaveQuickMealCommand { get; private set; } = null!;

    /// <summary>Leaves the sheet for the diary's own entry, the way in when there is no food card to pick.</summary>
    public AsyncRelayCommand AddMealInDiaryCommand { get; private set; } = null!;

    /// <summary>Wires the quick-add commands; called once from the constructor.</summary>
    private void InitializeQuickAddCommands()
    {
        SelectQuickMealCardCommand = new RelayCommand<QuickMealCardItem>(SelectQuickMealCard);
        SaveQuickMealCommand = new AsyncRelayCommand(SaveQuickMealAsync,
            () => !IsWritingMealEntry && HasPickedFood && PickedFoods.All(food => !food.HasAmountError),
            AsyncRelayCommandOptions.AllowConcurrentExecutions);
        RemovePickedFoodCommand = new RelayCommand<PickedFoodItem>(RemovePickedFood);
        AddMealInDiaryCommand = new AsyncRelayCommand(AddMealInDiaryAsync);
    }

    /// <summary>Closes the sheet and opens a diary entry for the meal the clock suggests.</summary>
    private async Task AddMealInDiaryAsync()
    {
        if (_navigateAsync is null || IsWritingMealEntry) return;
        var mealType = Enum.IsDefined(EntryMealType) ? EntryMealType : GuessNextMealType();
        CloseMealEntry();
        try
        {
            await _navigateAsync(NutritionNavigation.ToAddFood(mealType));
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Nutrition] Diary navigation failed ({ex.GetType().Name}).");
            ReportDiaryNavigationFailure();
        }
    }

    /// <summary>The current local date in the account's clock, so the saved item is dated today.</summary>
    private DateOnly Today => DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);

    /// <summary>Loads up to four real foods for the B28 cards: saved meal templates, then foods recently logged for
    /// this meal, or for other meals when this one has none. A card is saved to the current meal either way.
    /// The cards last seen for this meal show at once; new ones replace them only when they differ.</summary>
    public Task LoadQuickMealCardsAsync() =>
        _quickMealLoad is { IsCompleted: false } running ? running : _quickMealLoad = ReadQuickMealCardsAsync();

    /// <summary>Gets the sheet's foods ready after the page settled, so that opening it neither waits nor asks the server.</summary>
    public async Task PrepareAddMealAsync()
    {
        if (_createAddFood is not null)
        {
            await ReadyAddFood().PrepareAddFoodAsync(GuessNextMealType());
            return;
        }

        PrepareCommonFoods();
        await RefreshQuickMealsIfOldAsync();
    }

    private Task RefreshQuickMealsIfOldAsync() =>
        _quickMealsLoaded is { } loaded && loaded.Meal == GuessNextMealType() && _clock.GetUtcNow() - loaded.At < QuickMealsStayFresh
            ? Task.CompletedTask
            : LoadQuickMealCardsAsync();

    private async Task ReadQuickMealCardsAsync()
    {
        var accountRevision = _accountRevision;
        var mealType = GuessNextMealType();
        var screen = QuickMealScreen(mealType);
        var scope = screen is null ? null : await DayScopeAsync();
        if (accountRevision != _accountRevision) return;
        if (screen is null || scope is null)
        {
            var (loaded, problem) = await FetchQuickMealCardsAsync(mealType);
            if (accountRevision != _accountRevision) return;
            ShowQuickMealCards(loaded);
            if (problem is null) _quickMealsLoaded = (mealType, _clock.GetUtcNow());
            return;
        }

        var copy = await screen.HydrateAsync(scope);
        if (accountRevision != _accountRevision) return;
        if (copy is not null) ShowQuickMealCards(copy);
        var partial = copy;
        var result = await screen.RefreshAsync(scope, async _ =>
        {
            var (cards, failure) = await FetchQuickMealCardsAsync(mealType);
            if (failure is null) return cards;
            partial ??= cards;
            throw failure;
        });
        if (accountRevision != _accountRevision) return;
        if (result is ScreenRefreshResult.Applied or ScreenRefreshResult.Unchanged) _quickMealsLoaded = (mealType, _clock.GetUtcNow());
        var latest = screen.Current ?? partial;
        if (latest is not null && !ReferenceEquals(latest, copy) && !SameCards(latest, copy))
            ShowQuickMealCards(latest);
    }

    private static bool SameCards(QuickMealCardsSnapshot latest, QuickMealCardsSnapshot? shown) =>
        shown is not null && latest.HeadingKey == shown.HeadingKey && latest.Cards.SequenceEqual(shown.Cards);

    /// <summary>The cards from the server, with what loaded before a failure when there was one.</summary>
    private async Task<(QuickMealCardsSnapshot Cards, Exception? Failure)> FetchQuickMealCardsAsync(MealType mealType)
    {
        var cards = new List<QuickMealCardCopy>();
        var heading = string.Empty;
        try
        {
            if (_getRecipesAndTemplatesUseCase is not null)
            {
                var bundle = await _getRecipesAndTemplatesUseCase.ExecuteAsync();
                cards.AddRange(bundle.Templates.Take(MaximumQuickMealCards)
                    .Select(NutritionPresentationMapper.FromMealTemplate)
                    .Select(template => new QuickMealCardCopy(template.Name, template.TotalCalories, template.TotalProtein,
                        template.TotalCarbs, template.TotalFats, null)));
            }

            if (cards.Count < MaximumQuickMealCards && _dailyLogUseCase is not null)
            {
                // One read of the latest days serves both this meal and the others.
                var entries = await _dailyLogUseCase.GetRecentFoodsAsync(Today);
                var recent = RecentFoodShelf.Ingredients(entries, mealType);
                var fromOtherMeals = recent.Count == 0;
                if (fromOtherMeals) recent = RecentFoodShelf.Ingredients(entries, null);

                var templateCards = cards.Count;
                foreach (var item in recent)
                {
                    if (cards.Count >= MaximumQuickMealCards) break;
                    if (cards.Any(card => string.Equals(card.Name, item.Name, StringComparison.OrdinalIgnoreCase))) continue;
                    cards.Add(new QuickMealCardCopy(item.Name, (float)item.Calories, (float)item.Protein,
                        (float)item.Carbs, (float)item.Fat, item.CatalogFoodSeedCode,
                        item.ServingUnit == "g" ? (float)(item.ServingSize * item.ServingsCount) : 0f));
                }

                if (fromOtherMeals && cards.Count > templateCards)
                    heading = templateCards == 0 ? "Nutrition_MealCards_OtherMeals" : "Nutrition_MealCards_SavedAndOtherMeals";
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Nutrition] Loading quick meal cards failed ({ex.GetType().Name}).");
            return (new QuickMealCardsSnapshot(cards, heading), ex);
        }

        return (new QuickMealCardsSnapshot(cards, heading), null);
    }

    /// <summary>Shows the cards; a food she already picked stays marked.</summary>
    private void ShowQuickMealCards(QuickMealCardsSnapshot snapshot)
    {
        var loaded = new ObservableCollection<QuickMealCardItem>(snapshot.Cards.Select(ToCard));
        QuickMealCards = loaded;
        QuickMealHeading = snapshot.HeadingKey.Length == 0 ? string.Empty : UiTextCatalog.Get(snapshot.HeadingKey);
    }

    /// <summary>Builds a card from a saved copy of a meal template or a recently logged food.</summary>
    private static QuickMealCardItem ToCard(QuickMealCardCopy copy)
    {
        if (copy.Grams > 0f)
            return ToFoodCard(copy.Name, copy.Grams, copy.Calories, copy.Protein, copy.Carbs, copy.Fats, copy.CatalogFoodSeedCode);

        var calories = DisplayFormat.WholeNumber(copy.Calories);
        var protein = DisplayFormat.WholeNumber(copy.Protein);
        return new QuickMealCardItem
        {
            Name = copy.Name,
            FoodName = copy.Name,
            Detail = UiTextCatalog.Format("Nutrition_MealCards_DetailFormat", calories, protein),
            AccessibilityText = UiTextCatalog.Format("Nutrition_MealCards_A11yFormat", copy.Name, calories),
            Calories = copy.Calories,
            Protein = copy.Protein,
            Carbs = copy.Carbs,
            Fats = copy.Fats,
            CatalogFoodSeedCode = copy.CatalogFoodSeedCode
        };
    }

    /// <summary>Adds the card's food with its own portion, or removes it on a second tap.</summary>
    private void SelectQuickMealCard(QuickMealCardItem? card)
    {
        if (card is null || IsWritingMealEntry) return;
        if (PickedFoods.FirstOrDefault(food => food.Key == card.Key) is { } picked)
            PickedFoods.Remove(picked);
        else
            PickedFoods.Insert(0, new PickedFoodItem(card, CatalogFoodSearch.Find(card.CatalogFoodSeedCode)?.Slug, NotifyPickedFood));
        MarkPickedCards();
    }

    private void RemovePickedFood(PickedFoodItem? food)
    {
        if (food is null || !PickedFoods.Remove(food)) return;
        MarkPickedCards();
    }

    /// <summary>"Roast chicken breast, 100 g" for one food, "3 foods" for several.</summary>
    private static string AddedFoodsText(List<PickedFoodItem> foods) => foods is [var food]
        ? UiTextCatalog.Format("Nutrition_LoggedNote_FoodFormat", LoggedMealName.Display(food.Name), food.AmountText, food.UnitText)
        : UiTextCatalog.FormatPlural("Nutrition_LoggedNote_Foods", foods.Count);

    /// <summary>Closes the sheet at once and logs the picked foods behind the "Undo" note.</summary>
    private Task SaveQuickMealAsync()
    {
        if (_dailyLogUseCase is null || IsWritingMealEntry || !HasPickedFood || PickedFoods.Any(food => food.HasAmountError))
            return Task.CompletedTask;
        var added = new AddedFoods([.. PickedFoods], Enum.IsDefined(EntryMealType) ? EntryMealType : GuessNextMealType(), Today);
        PickedFoods.Clear();
        MarkPickedCards();
        IsMealEntryModalVisible = false;
        return LogAddedFoodsAsync(added);
    }

    /// <summary>Logs the foods that are not in the diary yet. When that fails, the note says so and offers to run this again.</summary>
    private async Task LogAddedFoodsAsync(AddedFoods added)
    {
        var accountRevision = _accountRevision;
        var name = AddedFoodsText(added.Foods);
        var save = WriteAddedFoodsAsync(added, accountRevision);
        var note = ShowLoggedNote(name, added.Foods.Sum(food => food.Calories), save, () => UndoAddedFoodsAsync(added.Saved, added.Date));
        var isSaved = await save;
        if (accountRevision != _accountRevision) return;
        if (!isSaved && !note.IsUndone) AddFailedLog(added, name, () => LogAddedFoodsAsync(added));
        if (added.Saved.Count > 0 && !note.IsUndone) await ReloadAfterQuickAddAsync(added.Date, accountRevision);
    }

    /// <summary>Writes each food as its own diary row. A food keeps its row id, so a second try after a lost answer does not
    /// log it twice.</summary>
    private async Task<bool> WriteAddedFoodsAsync(AddedFoods added, int accountRevision)
    {
        try
        {
            foreach (var food in added.Foods.Where(food => !added.Saved.Contains(food.Id)))
            {
                await _dailyLogUseCase!.SaveFoodItemAsync(added.Date, new LoggedFoodItemDto(
                    food.Id, Guid.Empty, added.MealType, food.Name, food.Amount, food.Unit, 1,
                    food.Calories, food.Protein, food.Carbs, food.Fats,
                    DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Utc), [],
                    CatalogFoodSeedCode: food.CatalogFoodSeedCode));
                if (accountRevision != _accountRevision) return false;
                added.Saved.Add(food.Id);
            }

            return true;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Nutrition] Quick meal save failed ({ex.GetType().Name}).");
            return false;
        }
    }

    /// <summary>The foods of one save and the diary rows it has written so far.</summary>
    private sealed record AddedFoods(List<PickedFoodItem> Foods, MealType MealType, DateOnly Date)
    {
        public List<Guid> Saved { get; } = [];
    }

    /// <summary>Takes the foods of one save out of the diary again.</summary>
    private async Task UndoAddedFoodsAsync(IReadOnlyList<Guid> ids, DateOnly date)
    {
        var accountRevision = _accountRevision;
        if (_dailyLogUseCase is null) return;
        try
        {
            foreach (var id in ids)
            {
                await _dailyLogUseCase.DeleteFoodItemAsync(id);
                if (accountRevision != _accountRevision) return;
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Nutrition] Quick meal undo failed ({ex.GetType().Name}).");
            if (accountRevision == _accountRevision) ShowPageStatus(UiTextCatalog.Get("Nutrition_MealCards_UndoFailed"));
        }

        await ReloadAfterQuickAddAsync(date, accountRevision);
    }

    /// <summary>Shows the day's new totals here and tells the other screens. A failed reload is not a failed save.</summary>
    private async Task ReloadAfterQuickAddAsync(DateOnly date, int accountRevision)
    {
        if (accountRevision != _accountRevision) return;
        _quickMealsLoaded = null;
        try
        {
            _loadedDay?.Clear();
            _loadGate.MarkStale();
            await _loadGate.RunAsync(LoadDataCoreAsync, this, true);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Nutrition] Reload after a quick add failed ({ex.GetType().Name}).");
        }

        if (accountRevision == _accountRevision) await NotifyQuickAddChangedAsync(date);
    }

    /// <summary>Tells Today and the diary that the day's totals changed, so they reload when visible.</summary>
    private async Task NotifyQuickAddChangedAsync(DateOnly date)
    {
        if (_changeNotifier is null || _userIdProvider is null) return;
        try
        {
            var userId = await _userIdProvider.GetCurrentUserIdAsync();
            if (userId > 0) _changeNotifier.NotifyNutritionChanged(userId, date);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Nutrition] Quick meal change notice failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Clears the quick-add state when the signed-in account changes.</summary>
    private void ResetQuickAddState()
    {
        ClearLoggedNotes();
        _quickMealLoad = null;
        _quickMealsLoaded = null;
        QuickMealCards = new ObservableCollection<QuickMealCardItem>();
        QuickMealHeading = string.Empty;
        ResetAddMealFoods();
    }

    /// <summary>Refreshes the visible empty state when the card list changes.</summary>
    partial void OnQuickMealCardsChanged(ObservableCollection<QuickMealCardItem> value)
    {
        OnPropertyChanged(nameof(HasQuickMealCards));
        MarkPickedCards();
    }
}
