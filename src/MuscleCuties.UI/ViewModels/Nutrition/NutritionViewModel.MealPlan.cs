// Today's meal plan: the saved copy, another dish, one-tap logging and its undo.
// Second half of NutritionViewModel; see its declaration for the full contract.

using System.Text.Json;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.Services.Formatting;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>The day plan. <see cref="_dayPlan"/> is what the cards show; every change goes through it and is saved for the
/// day and the account, so the plan opens as it was left.</summary>
public partial class NutritionViewModel
{
    private static readonly MealType[] PlanSlots = [MealType.Breakfast, MealType.Lunch, MealType.Dinner, MealType.Snack];

    private readonly ILocalCacheService? _snapshotCache;
    private readonly Dictionary<BreakfastPreference, CachedScreen<DayPlanSnapshot>> _planScreens = [];
    private readonly Dictionary<string, CachedScreen<MealIdeasSnapshot>> _ideasScreens = [];
    private readonly Dictionary<MealType, CachedScreen<QuickMealCardsSnapshot>> _quickMealScreens = [];
    private readonly HashSet<string> _savingSlots = [];
    private readonly HashSet<string> _refreshingSlots = [];
    private readonly Dictionary<string, string> _planNotes = [];
    // Planned dishes whose save failed. The row says so and offers to try again until the dish is logged or replaced.
    private readonly HashSet<string> _unsavedSlots = [];
    // One replacement at a time: the next one is planned around the dish the previous one brought.
    private readonly SemaphoreSlim _planRefreshLock = new(1, 1);
    // The next dish of every open slot, asked for while the menu is on screen. The key is the whole request, so an answer
    // planned around other meals is never shown.
    private readonly Dictionary<string, (string Key, Task<DayMealPlanItemDto> Answer)> _nextDishes = [];
    private int _nextDishesVersion;
    private DayPlanSnapshot? _dayPlan;
    private DateOnly _dayPlanDate;
    private int _planWriteVersion;
    // The diet and calories the plan and the ideas must fit; unknown until the day is on screen.
    private MealPlanSettings? _planSettings;
    private int _planSettingsVersion;
    // Meals being saved or removed now. A day read meanwhile may not know them yet.
    private readonly Dictionary<string, Func<NutritionDaySnapshot, NutritionDaySnapshot>> _runningDayEdits = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDayPlanError))]
    private string _dayPlanError = string.Empty;

    /// <summary>True when no plan could load and none was kept, so the four slots cannot fill.</summary>
    public bool HasDayPlanError => !string.IsNullOrEmpty(DayPlanError);
    /// <summary>Loads today's plan again without opening a sheet.</summary>
    public AsyncRelayCommand LoadDayPlanCommand { get; private set; } = null!;

    /// <summary>Logs a planned meal with its sides in one tap.</summary>
    public AsyncRelayCommand<DayMealPlanItem> LogPlannedMealCommand { get; private set; } = null!;
    /// <summary>Takes a meal logged from the plan out of the diary as a whole.</summary>
    public AsyncRelayCommand<DayMealPlanItem> UndoPlannedMealCommand { get; private set; } = null!;

    private void InitializeMealPlanCommands()
    {
        LoadDayPlanCommand = new AsyncRelayCommand(LoadDayPlanAsync);
        LogPlannedMealCommand = new AsyncRelayCommand<DayMealPlanItem>(LogPlannedMealAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        UndoPlannedMealCommand = new AsyncRelayCommand<DayMealPlanItem>(UndoPlannedMealAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
    }

    /// <summary>Drops the plan, the ideas and the food cards of the previous account.</summary>
    private void ResetMealPlan()
    {
        ForgetNextMealLog();
        foreach (var screen in _planScreens.Values) screen.Reset();
        foreach (var screen in _ideasScreens.Values) screen.Reset();
        foreach (var screen in _quickMealScreens.Values) screen.Reset();
        _dayPlan = null;
        _planSettings = null;
        _planSettingsVersion++;
        _unsavedSlots.Clear();
        _planWriteVersion++;
        _savingSlots.Clear();
        _runningDayEdits.Clear();
        _refreshingSlots.Clear();
        _planNotes.Clear();
        _nextDishes.Clear();
        _nextDishesVersion++;
        DayPlanError = string.Empty;
        DayPlanUnknownNote = string.Empty;
    }

    private CachedScreen<DayPlanSnapshot>? PlanScreen(BreakfastPreference preference) =>
        Screen(_planScreens, preference, $"meal-plan-{preference.ToString().ToLowerInvariant()}");

    private CachedScreen<MealIdeasSnapshot>? IdeasScreen(MealType mealType, BreakfastPreference preference)
    {
        var name = $"meal-ideas-{mealType}-{preference}".ToLowerInvariant();
        return Screen(_ideasScreens, name, name);
    }

    private CachedScreen<QuickMealCardsSnapshot>? QuickMealScreen(MealType mealType) =>
        Screen(_quickMealScreens, mealType, $"quick-meals-{mealType.ToString().ToLowerInvariant()}");

    private CachedScreen<T>? Screen<TKey, T>(Dictionary<TKey, CachedScreen<T>> screens, TKey key, string name)
        where TKey : notnull where T : class
    {
        if (_snapshotCache is null) return null;
        if (!screens.TryGetValue(key, out var screen))
            screens[key] = screen = new CachedScreen<T>(_snapshotCache, _clock, name, schemaVersion: 1, dateBound: true,
                comparer: JsonValueEqualityComparer<T>.Instance);
        return screen;
    }

    /// <summary>The diet or the targets were saved: every dish planned for the old ones goes from the screen now and from the
    /// saved copies right after, with or without a connection. The next load brings the new ones.</summary>
    public void ApplySavedNutritionSettings(string dietaryTags)
    {
        var settings = MealPlanSettings.From(dietaryTags, _planSettings?.Calories ?? 0f);
        _planSettings = settings;
        DropOutdatedDishes(all: true);
        _ = DropStoredDishesAsync(dietaryTags, settings, _planSettingsVersion);
    }

    /// <summary>Takes the diet and the targets the server uses. A change made elsewhere drops what no longer fits.</summary>
    private void ApplyPlanSettings(NutritionOverviewResponse day)
    {
        var previous = _planSettings;
        // An older server does not name the diet; the one saved on this device then stays.
        _planSettings = MealPlanSettings.From(day.DietaryTags ?? previous?.Diet, day.Targets.Calories);
        if (previous is null)
        {
            // The plan was answered before the day, so it is for the settings that just arrived.
            if (_dayPlan is { Settings: null, IsWaiting: false })
                _ = ChangePlanAsync(BreakfastPreference, plan => plan with { Settings = _planSettings });
        }
        else if (!previous.Matches(_planSettings) && DropOutdatedDishes(all: false))
        {
            _ = LoadDayPlanAsync();
        }
    }

    /// <summary>Clears the open slots, the prepared dishes and the ideas that were made for other settings. True when the plan
    /// on screen was one of them.</summary>
    private bool DropOutdatedDishes(bool all)
    {
        var settings = _planSettings;
        bool IsOutdated(MealPlanSettings? madeFor) => all || settings?.Matches(madeFor) != true;
        var isPlanOutdated = _dayPlan is { } shown && IsOutdated(shown.Settings);
        if (all || isPlanOutdated)
        {
            _planSettingsVersion++;
            _planWriteVersion++;
            _nextDishes.Clear();
            _nextDishesVersion++;
            _planNotes.Clear();
            _refreshingSlots.Clear();
            _unsavedSlots.Clear();
        }
        if (isPlanOutdated)
            _ = ChangePlanAsync(BreakfastPreference, plan => plan.ForSettings(settings));
        foreach (var (preference, screen) in _planScreens)
            if (preference != BreakfastPreference && screen is { Current: { } plan, Scope: { } scope } && IsOutdated(plan.Settings))
                _ = SaveLocallyAsync(screen, scope, plan.ForSettings(settings));

        var hasOutdatedIdeas = all;
        foreach (var screen in _ideasScreens.Values.Where(screen => screen.Current is not { } ideas || IsOutdated(ideas.Settings)))
        {
            hasOutdatedIdeas = true;
            screen.Reset();
        }
        if (!hasOutdatedIdeas) return isPlanOutdated;
        _suggestionLoadVersion++;
        _shownConceptNames.Clear();
        MealSuggestions = [];
        SelectedMealDetail = null;
        IsMealDetailVisible = false;
        IsLoadingSuggestions = false;
        if (IsSuggestionModalVisible) _ = LoadSuggestionsAsync();
        else NotifySuggestionProperties();
        return isPlanOutdated;
    }

    /// <summary>Clears the copies this session has not opened, and gives the saved day the new diet, so a start without a
    /// connection cannot match an old plan.</summary>
    private async Task DropStoredDishesAsync(string dietaryTags, MealPlanSettings settings, int settingsVersion)
    {
        try
        {
            if (await DayScopeAsync() is not { } scope || settingsVersion != _planSettingsVersion) return;
            foreach (var preference in Enum.GetValues<BreakfastPreference>())
            {
                foreach (var mealType in PlanSlots)
                    if (IdeasScreen(mealType, preference) is { } ideas) await ideas.DiscardStoredCopyAsync(scope);
                if (PlanScreen(preference) is not { } plan || plan.Current is not null) continue;
                var stored = await plan.HydrateAsync(scope);
                if (settingsVersion != _planSettingsVersion) return;
                if (stored is { IsWaiting: false } && plan.Freshness != ScreenFreshness.Live)
                    await SaveLocallyAsync(plan, scope, stored.ForSettings(settings));
                if (settingsVersion != _planSettingsVersion) return;
            }

            if (_daySnapshot is not { } day) return;
            if (day.Current is null) await day.HydrateAsync(scope);
            if (settingsVersion != _planSettingsVersion || day.Current is not { } saved || day.Scope != scope) return;
            await SaveLocallyAsync(day, scope, saved with { Overview = saved.Overview with { DietaryTags = dietaryTags } });
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Nutrition] Clearing the saved meals failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>The saved plan. A copy made for other settings, or for unknown ones, only keeps what she logged.</summary>
    private async Task<DayPlanSnapshot?> HydratePlanAsync(CachedScreen<DayPlanSnapshot> screen, ScreenScope scope)
    {
        var copy = await screen.HydrateAsync(scope);
        if (copy is null || screen.Freshness == ScreenFreshness.Live || _planSettings?.Matches(copy.Settings) == true)
            return copy;
        await SaveLocallyAsync(screen, scope, copy.ForSettings(_planSettings));
        return screen.Current;
    }

    /// <summary>The saved ideas, or null when they were made for other settings.</summary>
    private async Task<MealIdeasSnapshot?> HydrateIdeasAsync(CachedScreen<MealIdeasSnapshot> screen, ScreenScope scope)
    {
        var copy = await screen.HydrateAsync(scope);
        if (copy is null || screen.Freshness == ScreenFreshness.Live || _planSettings?.Matches(copy.Settings) == true)
            return copy;
        screen.Reset();
        return null;
    }

    /// <summary>Fills today's plan with the Nutrition day, without opening a sheet, and gets the ideas for the next meal
    /// ready.</summary>
    private async Task PrefetchMealPlanAsync(ScreenScope scope)
    {
        var accountRevision = _accountRevision;
        var preference = BreakfastPreference;
        try
        {
            if (PlanScreen(preference) is { } plan)
            {
                var copy = await HydratePlanAsync(plan, scope);
                if (accountRevision != _accountRevision) return;
                if (preference == BreakfastPreference)
                {
                    if (copy is null) ShowPendingPlan();
                    else if (!ReferenceEquals(copy, _dayPlan)) ShowPlan(copy);
                }
                var loaded = await RefreshPlanAsync(plan, scope, preference, accountRevision);
                if (accountRevision != _accountRevision) return;
                if (!loaded && preference == BreakfastPreference && _dayPlan is not { IsWaiting: false }) ReportPlanFailure();
                if (loaded) _ = PrepareNextDishesAsync();
            }

            var mealType = GuessNextMealType();
            if (IdeasScreen(mealType, preference) is { } ideas && await HydrateIdeasAsync(ideas, scope) is null &&
                accountRevision == _accountRevision)
                await ideas.RefreshAsync(scope, token => FetchIdeasAsync(mealType, preference, token));
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Nutrition] Meal plan prefetch failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Opens today's plan: the saved copy at once, then the server's answer without a cover.</summary>
    private async Task LoadDayPlanAsync()
    {
        if (_breakfastTargetsNeedRefresh)
        {
            await RefreshBreakfastPreferenceAsync();
            return;
        }

        var accountRevision = _accountRevision;
        var preference = BreakfastPreference;
        bool IsCurrent() => accountRevision == _accountRevision && preference == BreakfastPreference;
        var loaded = false;
        try
        {
            await ShowStoredPlanAsync();
            if (!IsCurrent()) return;
            var screen = PlanScreen(preference);
            var scope = screen is null ? null : await DayScopeAsync();
            if (!IsCurrent()) return;
            loaded = await RefreshPlanAsync(screen, scope, preference, accountRevision);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[NutritionViewModel] Day meal plan failed ({ex.GetType().Name}).");
        }

        if (!IsCurrent()) return;
        // A plan on screen stays; only empty slots need to say that nothing could load.
        if (!loaded && _dayPlan is not { IsWaiting: false }) ReportPlanFailure();
        if (loaded) _ = PrepareNextDishesAsync();
        NotifySuggestionProperties();
    }

    private void ReportPlanFailure()
    {
        DayPlanError = UiTextCatalog.Get("Nutrition_Suggestions_DayPlanLoadFailed");
        NotifySuggestionProperties();
    }

    /// <summary>Shows the plan kept for today and the current preference, or the four slots waiting for their dishes.</summary>
    private async Task ShowStoredPlanAsync()
    {
        var accountRevision = _accountRevision;
        var preference = BreakfastPreference;
        if (PlanScreen(preference) is { } screen && await DayScopeAsync() is { } scope)
        {
            var copy = await HydratePlanAsync(screen, scope);
            if (accountRevision != _accountRevision || preference != BreakfastPreference) return;
            if (copy is null) ShowPendingPlan();
            else if (!ReferenceEquals(copy, _dayPlan)) ShowPlan(copy);
        }
        else if (accountRevision == _accountRevision &&
                 (_dayPlan is null || _breakfastTargetsNeedRefresh || _dayPlanDate != DateOnly.FromDateTime(DateTime.Today)))
        {
            ShowPendingPlan();
        }
    }

    /// <summary>Asks the server for today's plan and joins it with what is on screen. False when there was no answer
    /// or changes on screen overtook it twice.</summary>
    private async Task<bool> RefreshPlanAsync(CachedScreen<DayPlanSnapshot>? screen, ScreenScope? scope,
        BreakfastPreference preference, int accountRevision)
    {
        bool IsCurrent() => accountRevision == _accountRevision && preference == BreakfastPreference;
        if (screen is null || scope is null)
        {
            var writes = _planWriteVersion;
            var settings = _planSettings;
            var fetched = await FetchPlanAsync(_dayPlan, preference, CancellationToken.None);
            // An answer that started before a tap on the plan is older than what is on screen.
            if (IsCurrent() && writes == _planWriteVersion)
                ShowPlan(JoinPlan(_dayPlan, fetched, settings));
            return true;
        }

        var result = await screen.RefreshAsync(scope, async token =>
        {
            var settings = _planSettings;
            var current = screen.Current;
            return JoinPlan(current, await FetchPlanAsync(current, preference, token), settings);
        });
        if (IsCurrent() && screen.Current is { } latest && !ReferenceEquals(latest, _dayPlan))
            ShowPlan(latest);
        return result is not (ScreenRefreshResult.Failed or ScreenRefreshResult.Offline or ScreenRefreshResult.Discarded);
    }

    /// <summary>Joins the answer with the plan it was asked for and notes the settings it fits: the diet known when it was
    /// asked for and the calories the server planned with.</summary>
    private DayPlanSnapshot JoinPlan(DayPlanSnapshot? current, IReadOnlyList<DayMealPlanItemDto> fetched, MealPlanSettings? settings) =>
        DayPlanSnapshot.Merge(current, fetched, _savingSlots) with
        {
            Settings = (settings ?? _planSettings) is { } known && fetched.Count > 0
                ? known with { Calories = fetched[0].DailyCaloriesTarget } : settings
        };

    /// <summary>The plan for today. Once a plan is on screen the request carries it, so the server fits what is still open
    /// around the diary and keeps the dishes she chose.</summary>
    private Task<IReadOnlyList<DayMealPlanItemDto>> FetchPlanAsync(DayPlanSnapshot? current, BreakfastPreference preference,
        CancellationToken cancellationToken) => current is not { IsWaiting: false }
        ? _overviewUseCase.GetDayMealPlanAsync(preference.ToString(), cancellationToken)
        : _overviewUseCase.GetDayMealPlanAsync(current.Screen(), preference.ToString(), cancellationToken);

    /// <summary>The page's own layout while no plan is known: four slots with their targets, without a cover.</summary>
    private void ShowPendingPlan()
    {
        _dayPlan = null;
        DayPlanError = string.Empty;
        DayPlanUnknownNote = string.Empty;
        var share = _mealDistribution;
        DayPlanMeals = new ObservableCollection<DayMealPlanItem>(PlanSlots.Select(slot =>
        {
            var part = slot switch
            {
                MealType.Breakfast => share?.Breakfast,
                MealType.Lunch => share?.Lunch,
                MealType.Dinner => share?.Dinner,
                _ => share?.Snack
            } ?? 0f;
            return new DayMealPlanItem(slot,
                NutritionPresentationMapper.FromMealTargetValues(TargetCalories * part, TargetProtein * part,
                    TargetCarbs * part, TargetFats * part),
                TargetCalories, false, false, null, IsPending: true);
        }));
        NotifySuggestionProperties();
    }

    /// <summary>Puts a plan on the four cards and works out what the day adds up to.</summary>
    private void ShowPlan(DayPlanSnapshot plan)
    {
        var previous = _dayPlan;
        if (_nextMealLog is { } today && today.Day != DateOnly.FromDateTime(DateTime.Today)) ForgetNextMealLog();
        _dayPlan = plan;
        DayPlanError = string.Empty;
        _dayPlanDate = DateOnly.FromDateTime(DateTime.Today);
        DayPlanUnknownNote = DescribeMissingData(plan);

        var items = plan.Items.Select(item => ToPlanItem(plan, item, previous)).ToList();
        if (DayPlanMeals.Count == items.Count && !DayPlanMeals.Any(item => item.IsPending) &&
            DayPlanMeals.Select(item => item.MealType).SequenceEqual(items.Select(item => item.MealType)))
        {
            // Only the cards that changed are drawn again, so the list keeps its place.
            for (var i = 0; i < items.Count; i++)
                if (DayPlanMeals[i] != items[i])
                    DayPlanMeals[i] = items[i];
        }
        else
        {
            DayPlanMeals = new ObservableCollection<DayMealPlanItem>(items);
        }

        // The day's coverage can change while the cards stay the same.
        RefreshDayMenu();
        NotifySuggestionProperties();
    }

    private DayMealPlanItem ToPlanItem(DayPlanSnapshot plan, DayMealPlanItemDto item, DayPlanSnapshot? previous)
    {
        var slot = Enum.TryParse<MealType>(item.MealType, true, out var parsed) ? parsed : MealType.Lunch;
        var saving = _savingSlots.Contains(item.MealType);
        var entry = plan.LoggedIn(item.MealType);
        // The same dish keeps its card model, so an unchanged card compares equal.
        var known = DayPlanMeals.FirstOrDefault(shown => shown.MealType == slot && !shown.IsPending)?.Suggestion;
        var sameDish = item.Suggestion is not null && known is not null && ReferenceEquals(item.Suggestion,
            previous?.Items.FirstOrDefault(shown => shown.MealType == item.MealType)?.Suggestion);
        return new DayMealPlanItem(
            slot,
            NutritionPresentationMapper.FromMealTargetValues(item.TargetCalories, item.TargetProtein, item.TargetCarbs, item.TargetFats),
            item.DailyCaloriesTarget,
            // A copy saved while a meal was still being stored does not claim that the meal is in the diary.
            item.IsAlreadyLogged && (entry is null || entry.IsSaved || saving),
            _refreshingSlots.Contains(item.MealType),
            item.Suggestion is null ? null
                : sameDish ? known : MapSuggestionDtoToItem(NutritionPresentationMapper.FromSuggestion(item.Suggestion)),
            LocalizeServerError(item.ErrorMessage),
            _unsavedSlots.Contains(item.MealType) ? UiTextCatalog.Get("Nutrition_DayMenu_NotSaved")
                : _planNotes.GetValueOrDefault(item.MealType, string.Empty),
            entry is not null,
            saving,
            IsPending: plan.IsWaiting && item.Suggestion is null && !item.IsAlreadyLogged,
            IsUnsaved: _unsavedSlots.Contains(item.MealType));
    }

    /// <summary>A server reason in the app language. A reason this build does not know is replaced by the general one, so
    /// no English sentence reaches a Russian screen.</summary>
    private static string LocalizeServerError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return string.Empty;
        var text = UiTextCatalog.TranslateRuntimeText(message);
        return IsRussianUi() && string.Equals(text, message, StringComparison.Ordinal)
            ? UiTextCatalog.Get("Nutrition_DayPlan_NoMealMatched")
            : text;
    }

    /// <summary>The foods of the plan that lack a value for a tracked nutrient, or nothing when all are known.</summary>
    private static string DescribeMissingData(DayPlanSnapshot plan) =>
        plan.Items.FirstOrDefault()?.UnknownMicronutrientNames is { Count: > 0 } unknown
            ? DayPlanDataNote.Describe(plan.Items.Select(item => item.Suggestion).OfType<MealSuggestionDto>(), unknown)
            : string.Empty;

    /// <summary>Shows a change to the plan at once and saves it. A plan loading meanwhile cannot undo it.</summary>
    private async Task ChangePlanAsync(BreakfastPreference preference, Func<DayPlanSnapshot, DayPlanSnapshot> change)
    {
        var onScreen = preference == BreakfastPreference;
        var screen = _planScreens.GetValueOrDefault(preference);
        if ((screen?.Current ?? (onScreen ? _dayPlan : null)) is not { } current)
            return;

        var next = change(current);
        _planWriteVersion++;
        if (onScreen) ShowPlan(next);
        if (screen?.Scope is { } scope)
            await SaveLocallyAsync(screen, scope, next);
    }

    /// <summary>Shows a change to today's diary at once, before the server confirms it.</summary>
    /// <param name="overtakesReads">Also drops an answer that is still on its way and may be older than this change.</param>
    private async Task ChangeDayAsync(Func<NutritionDaySnapshot, NutritionDaySnapshot> change, bool overtakesReads = false)
    {
        if (_daySnapshot is not { Current: { } current, Scope: { } scope } screen ||
            scope.LocalDate != DateOnly.FromDateTime(DateTime.Today))
            return;
        var next = change(current);
        var isSame = ReferenceEquals(next, current);
        if (isSame && !overtakesReads) return;
        if (!isSame) ApplyDay(next);
        _loadedDay?.Set(scope.AccountId, DateOnly.FromDateTime(DateTime.Today), next.Overview);
        await SaveLocallyAsync(screen, scope, next);
    }

    private NutritionDaySnapshot WithRunningEdits(NutritionDaySnapshot day) =>
        _runningDayEdits.Values.Aggregate(day, (current, edit) => edit(current));

    private static async Task SaveLocallyAsync<T>(CachedScreen<T> screen, ScreenScope scope, T value) where T : class
    {
        try
        {
            await screen.ApplyLocalWriteAsync(scope, _ => value);
        }
        catch (Exception ex)
        {
            // The copy on the device is a convenience; the change itself is already on screen.
            Trace.WriteLine($"[Nutrition] Saving a screen copy failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Replaces one meal of the day plan with a fresh proposal for the same slot.</summary>
    private void RefreshDayMeal(DayMealPlanItem? item)
    {
        if (item is null || !item.CanRefresh)
            return;

        _ = RefreshDayMealAsync(item.MealType.ToString());
    }

    /// <summary>Replaces one dish. The request says what was refused and what the other slots show, and the answer updates
    /// the day's coverage on every card.</summary>
    private async Task RefreshDayMealAsync(string slot)
    {
        var accountRevision = _accountRevision;
        var preference = BreakfastPreference;
        var settingsVersion = _planSettingsVersion;
        if (_dayPlan is null || !_refreshingSlots.Add(slot))
            return;

        _planNotes.Remove(slot);
        // Trying again would save the dish that is no longer on the card.
        _unsavedSlots.Remove(slot);
        // A dish that is ready appears with the tap, so the card shows no progress for it.
        if (NextDish(_dayPlan, slot, preference) is not { IsCompletedSuccessfully: true })
            ShowPlan(_dayPlan);
        await _planRefreshLock.WaitAsync();
        try
        {
            if (accountRevision != _accountRevision) return;
            if (preference != BreakfastPreference || settingsVersion != _planSettingsVersion || _dayPlan is not { } plan) return;
            var answer = await AskForDishAsync(plan, slot, preference);
            // A dish asked for before the diet changed is not shown after it.
            if (accountRevision != _accountRevision || settingsVersion != _planSettingsVersion) return;
            if (answer.Suggestion is null)
                _planNotes[slot] = LocalizeServerError(answer.ErrorMessage) is { Length: > 0 } reason
                    ? reason : UiTextCatalog.Get("Ui_Nutrition_Error_RefreshMeal");
            _refreshingSlots.Remove(slot);
            await ChangePlanAsync(preference, current => current.WithReplacement(answer));
            _ = PrepareNextDishesAsync();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[NutritionViewModel] Meal suggestion refresh failed ({ex.GetType().Name}).");
            if (accountRevision == _accountRevision && settingsVersion == _planSettingsVersion)
                _planNotes[slot] = UiTextCatalog.Get("Ui_Nutrition_Error_RefreshMeal");
        }
        finally
        {
            _planRefreshLock.Release();
            if (accountRevision == _accountRevision && settingsVersion == _planSettingsVersion)
            {
                _refreshingSlots.Remove(slot);
                if (_dayPlan is { } shown) ShowPlan(shown);
            }
        }
    }

    /// <summary>The dish prepared for exactly this plan, or null.</summary>
    private Task<DayMealPlanItemDto>? NextDish(DayPlanSnapshot plan, string slot, BreakfastPreference preference) =>
        _nextDishes.TryGetValue(slot, out var next) && next.Key == NextDishKey(plan, slot, preference) ? next.Answer : null;

    private static string NextDishKey(DayPlanSnapshot plan, string slot, BreakfastPreference preference) =>
        JsonSerializer.Serialize((object[])[DateOnly.FromDateTime(DateTime.Today), preference, plan.RefreshRequest(slot),
            plan.Items.Select(item => item.Logged)]);

    private async Task<DayMealPlanItemDto> AskForDishAsync(DayPlanSnapshot plan, string slot, BreakfastPreference preference)
    {
        if (NextDish(plan, slot, preference) is { } next)
        {
            try
            {
                return await next;
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[Nutrition] A prepared dish failed ({ex.GetType().Name}); asking again.");
            }
        }
        return await _overviewUseCase.RefreshDayMealAsync(plan.RefreshRequest(slot), preference.ToString());
    }

    /// <summary>Asks for the next dish of every open slot, one after another. It stops when the plan on screen changes, and
    /// a failure stays silent: the tap then asks the server itself.</summary>
    private async Task PrepareNextDishesAsync()
    {
        var version = ++_nextDishesVersion;
        try
        {
            foreach (var slot in PlanSlots.Select(slot => slot.ToString()))
            {
                if (version != _nextDishesVersion || _dayPlan is not { } plan) return;
                var preference = BreakfastPreference;
                if (plan.Items.FirstOrDefault(item => item.MealType == slot) is not { IsAlreadyLogged: false, Suggestion: not null } ||
                    NextDish(plan, slot, preference) is { IsFaulted: false, IsCanceled: false })
                    continue;
                var answer = _overviewUseCase.RefreshDayMealAsync(plan.RefreshRequest(slot), preference.ToString());
                _nextDishes[slot] = (NextDishKey(plan, slot, preference), answer);
                await answer;
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Nutrition] Preparing the next dishes failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Logs a planned dish with its sides under their catalog ids. The plan and the diary show it at once; when the
    /// save fails both go back and the card says so. Trying the same dish again reuses the id. After a swap the earlier save,
    /// which may have arrived without an answer, is removed first, so the slot never holds two meals.</summary>
    private async Task LogPlannedMealAsync(DayMealPlanItem? item)
    {
        var accountRevision = _accountRevision;
        var preference = BreakfastPreference;
        if (item is not { CanLog: true, Suggestion: { } card } || _dayPlan is not { } plan) return;
        var slot = item.MealType.ToString();
        if (plan.Items.FirstOrDefault(shown => shown.MealType == slot)?.Suggestion is not { } dish || !_savingSlots.Add(slot))
            return;

        var requestId = plan.RequestIdFor(slot);
        var date = DateOnly.FromDateTime(DateTime.Today);
        var now = DateTime.Now;
        _planNotes.Remove(slot);
        _unsavedSlots.Remove(slot);
        try
        {
            await ChangePlanAsync(preference, current => current.WithLogged(slot, requestId, isSaved: false));
            NutritionDaySnapshot AddMeal(NutritionDaySnapshot day) =>
                PlannedMealDiaryEdit.Add(day, requestId, slot, card.ConceptName, DisplayFormat.Time(now), dish);
            _runningDayEdits[slot] = AddMeal;
            await ChangeDayAsync(AddMeal);
            foreach (var earlier in plan.WithLogged(slot, requestId, isSaved: false).LoggedIn(slot)?.Unresolved ?? [])
                await _overviewUseCase.DeleteMealAsync(earlier);
            await _overviewUseCase.LogMealAsync(new LogMealRequest(date, slot, now.TimeOfDay,
                PlannedMealDiaryEdit.Ingredients(dish), card.ConceptName, CurrentPhase.ToString(), requestId));
            if (accountRevision != _accountRevision) return;
            _savingSlots.Remove(slot);
            _runningDayEdits.Remove(slot);
            await ChangeDayAsync(AddMeal, overtakesReads: true);
            await ChangePlanAsync(preference, current => current.WithLogged(slot, requestId, isSaved: true));
            TriggerCelebration();
            await ReloadDayAsync(accountRevision);
            if (accountRevision == _accountRevision) await NotifyQuickAddChangedAsync(date);
        }
        catch when (accountRevision != _accountRevision)
        {
            // The old account's operation must not update this screen.
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Nutrition] Logging a planned meal failed ({ex.GetType().Name}).");
            _savingSlots.Remove(slot);
            _runningDayEdits.Remove(slot);
            if (accountRevision == _accountRevision) _unsavedSlots.Add(slot);
            await ChangePlanAsync(preference, current => current.WithFailedLog(slot));
            await ChangeDayAsync(day => PlannedMealDiaryEdit.Remove(day, requestId, dish));
            if (accountRevision != _accountRevision) return;
            await ReloadDayAsync(accountRevision);
            // A timeout can hide a save that did arrive; the diary knows.
            if (accountRevision != _accountRevision || Meals.All(meal => meal.HistoryId != requestId)) return;
            _unsavedSlots.Remove(slot);
            await ChangePlanAsync(preference, current => current.WithLogged(slot, requestId, isSaved: true));
        }
    }

    /// <summary>Removes the whole meal that was logged from this card and opens the slot again.</summary>
    private async Task UndoPlannedMealAsync(DayMealPlanItem? item)
    {
        var accountRevision = _accountRevision;
        var preference = BreakfastPreference;
        if (item is not { CanUndoLog: true } || _dayPlan is not { } plan) return;
        var slot = item.MealType.ToString();
        if (_nextMealLog?.Slot == item.MealType) ForgetNextMealLog();
        if (plan.LoggedIn(slot) is not { } logged || !_savingSlots.Add(slot)) return;
        var dish = plan.Items.FirstOrDefault(shown => shown.MealType == slot)?.Suggestion;
        var date = DateOnly.FromDateTime(DateTime.Today);
        _planNotes.Remove(slot);
        try
        {
            await ChangePlanAsync(preference, current => current.WithoutLogged(slot));
            NutritionDaySnapshot RemoveMeal(NutritionDaySnapshot day) => PlannedMealDiaryEdit.Remove(day, logged.RequestId, dish);
            _runningDayEdits[slot] = RemoveMeal;
            await ChangeDayAsync(RemoveMeal);
            await _overviewUseCase.DeleteMealAsync(logged.RequestId);
            if (accountRevision != _accountRevision) return;
            _savingSlots.Remove(slot);
            _runningDayEdits.Remove(slot);
            await ChangeDayAsync(RemoveMeal, overtakesReads: true);
            await ChangePlanAsync(preference, current => current.WithoutLogged(slot));
            await ReloadDayAsync(accountRevision);
            if (accountRevision == _accountRevision) await NotifyQuickAddChangedAsync(date);
        }
        catch when (accountRevision != _accountRevision)
        {
            // The old account's operation must not update this screen.
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Nutrition] Removing a planned meal failed ({ex.GetType().Name}).");
            _savingSlots.Remove(slot);
            _runningDayEdits.Remove(slot);
            _planNotes[slot] = UiTextCatalog.Get("Nutrition_DayPlan_UndoFailed");
            await ChangePlanAsync(preference, current => current.WithLogged(slot, logged.RequestId, isSaved: true));
            if (dish is not null)
                await ChangeDayAsync(day => PlannedMealDiaryEdit.Add(day, logged.RequestId, slot,
                    item.Suggestion?.ConceptName ?? dish.ConceptName, DisplayFormat.Time(DateTime.Now), dish));
            await ReloadDayAsync(accountRevision);
        }
    }

    /// <summary>Reloads the day behind what is on screen.</summary>
    private async Task ReloadDayAsync(int accountRevision)
    {
        if (accountRevision != _accountRevision) return;
        try
        {
            _loadedDay?.Clear();
            _loadGate.MarkStale(discardLoadedState: false);
            await _loadGate.RunAsync(LoadDataCoreAsync, this, true);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Nutrition] Reloading the day failed ({ex.GetType().Name}).");
        }
    }
}
