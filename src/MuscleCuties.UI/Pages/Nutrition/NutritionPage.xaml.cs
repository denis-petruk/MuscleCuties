using System.ComponentModel;
using MuscleCuties.UI.Controls.Nutrition;
using MuscleCuties.UI.Controls.Shared;
using MuscleCuties.UI.Navigation;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UI.ViewModels.Nutrition;

namespace MuscleCuties.UI.Pages.Nutrition;

/// <summary>
///     Nutrition tab: daily meals, macro balance, phase focus, and the add-meal and suggestion sheets.
/// </summary>
public partial class NutritionPage : ContentPage, IQueryAttributable, ISheetHost
{
    private readonly NutritionViewModel _viewModel;
    private readonly IFoodSearchDictation _dictation;
    private int _lastCelebrationToken;
    private bool _hasPlayedEntry;
    private bool _isOpeningDiary;
    private bool _pendingQuickAdd;

    /// <summary>Takes its view model and binds before presentation so the loading overlay is active immediately.</summary>
    public NutritionPage(NutritionViewModel vm, IFoodSearchDictation dictation)
    {
        _dictation = dictation;
        _viewModel = vm;
        PlanFoodLookup.Warm();
        // Bind before the page is presented so PageLoadingOverlay (which
        // binds to IPageLoadAware on BindingContext) is active from the
        // first render, gating the page behind the async load.
        this.InitializeAndBind(InitializeComponent, vm);
    }

    /// <summary>Loads the day, and plays the shared page entrance once, when the tab first appears.</summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        // Saving the targets returns to this retained tab without OnNavigatedTo. A day that is still fresh is not asked for again.
        _viewModel.ReattachPropertyChanged(OnViewModelPropertyChanged);
        this.BeginPageLoad(() => _viewModel.LoadDataCommand.ExecuteAsync(null));
        if (_hasPlayedEntry)
            return;

        _hasPlayedEntry = true;
        _ = PageEntryMotion.PlayAsync(PageRoot);
        FirstShowScroll.HoldTop(NutritionScroll);
    }

    /// <summary>Reloads the day when navigated to.</summary>
    protected override void OnNavigatedTo(NavigatedToEventArgs args)
    {
        base.OnNavigatedTo(args);
        _viewModel.ReattachPropertyChanged(OnViewModelPropertyChanged);
        this.BeginPageLoad(async () =>
        {
            await _viewModel.LoadDataCommand.ExecuteAsync(null);
            await LoadRequestedViewsAsync();
            if (_pendingQuickAdd)
            {
                _pendingQuickAdd = false;
                _viewModel.OpenMealEntryCommand.Execute(null);
                await LoadRequestedViewsAsync();
            }
        });
        this.BeginDeferredLoad(LoadDeferredCardsAsync);
    }

    /// <summary>Remembers a Quick Add request from Today so the Add meal sheet opens once the day loads.</summary>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        // Removed once read: Shell hands the same query back when the user returns from the diary.
        if (query.Remove("quickAdd", out var value) &&
            string.Equals(value?.ToString(), "meal", StringComparison.OrdinalIgnoreCase))
            _pendingQuickAdd = true;
    }

    /// <summary>Opens the diary, and on failure reports it on the page instead of leaving the tap doing nothing.</summary>
    private async void OnOpenDailyFoodLogClicked(object? sender, EventArgs e)
    {
        if (_isOpeningDiary || Shell.Current is not { } shell)
            return;

        _isOpeningDiary = true;
        try
        {
            await shell.GoToAsync(NutritionNavigation.FoodLogRoute, false);
        }
        catch (Exception exception)
        {
            Trace.TraceError($"[Nutrition] Diary navigation failed: {exception.GetType().Name}");
            _viewModel.ReportDiaryNavigationFailure();
        }
        finally
        {
            _isOpeningDiary = false;
        }
    }

    /// <summary>Gets Add meal ready while the page is idle: its foods, then its hidden view, so the first tap only shows it.</summary>
    private async Task LoadDeferredCardsAsync()
    {
        await _viewModel.PrepareAddMealAsync();
        await LoadAddFoodSheetAsync();
        _viewModel.PrepareNextRecipe();
    }

    /// <summary>Releases the page when navigated away from.</summary>
    protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
    {
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        base.OnNavigatedFrom(args);
    }

    /// <summary>Stops the view model when the page goes away.</summary>
    protected override void OnDisappearing()
    {
        LoadedAddFoodSheet?.CancelVoice();
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        base.OnDisappearing();
    }

    /// <summary>Applies the nutrition changes the view model reports.</summary>
    private async void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(NutritionViewModel.IsMealEditorVisible) or
            nameof(NutritionViewModel.IsMealEntryModalVisible) or
            nameof(NutritionViewModel.AddFood) or
            nameof(NutritionViewModel.IsBreakdownModalVisible) or
            nameof(NutritionViewModel.IsSuggestionModalVisible) or
            nameof(NutritionViewModel.IsDaySheetVisible) or
            nameof(NutritionViewModel.IsMealDetailVisible) or
            nameof(NutritionViewModel.IsDishDetailVisible) or
            nameof(NutritionViewModel.CelebrationToken)))
            return;

        await PageLoadExtensions.PresentModalSafelyAsync(_viewModel, nameof(NutritionPage), async () =>
        {
            await LoadRequestedViewsAsync();
            if (e.PropertyName != nameof(NutritionViewModel.CelebrationToken) ||
                _viewModel.CelebrationToken <= 0 || _viewModel.CelebrationToken == _lastCelebrationToken)
                return;

            _lastCelebrationToken = _viewModel.CelebrationToken;
            SaluteOverlay.IsVisible = true;
            try
            {
                await SaluteOverlay.LoadIfNeededAsync(true);
                await ((PhaseSaluteOverlay)SaluteOverlay.Content).PlayAsync(_viewModel.CelebrationIconSource);
            }
            finally
            {
                SaluteOverlay.IsVisible = false;
            }
        });
    }

    /// <summary>Loads whichever modal the view model has asked for, treating an editor-to-entry handoff as one
    /// presentation rather than two.</summary>
    private async Task LoadRequestedViewsAsync()
    {
        var handoffToEditor = NutritionMealEntryHandoff.IsHandoff(
            _viewModel.IsMealEditorVisible, _viewModel.IsMealEntryModalVisible);
        var editorPresented = false;
        await MealEditor.LoadIfNeededAsync(_viewModel.IsMealEditorVisible);
        if (handoffToEditor && MealEditor.Content is AnimatedModalView editorModal)
        {
            // The editor sits behind the chooser in the page grid. Finish its presentation
            // before dismissing the chooser so no frame exposes the page between the two sheets.
            editorPresented = editorModal.CompleteOpenTransition();
            // On a later meal the editor is already built, so its IsOpen binding can arrive just after
            // this handler runs. Wait a few dispatcher turns before deciding the chooser must stay.
            for (var attempt = 0; !editorPresented && attempt < 12; attempt++)
            {
                await Task.Delay(16);
                editorPresented = editorModal.CompleteOpenTransition();
            }
        }

        await LoadBreakdownViewAsync();
        await Suggestions.LoadIfNeededAsync(_viewModel.IsSuggestionModalVisible);
        await DaySheet.LoadIfNeededAsync(_viewModel.IsDaySheetVisible);
        await MealDetail.LoadIfNeededAsync(_viewModel.IsMealDetailVisible);
        await DishSheet.LoadIfNeededAsync(_viewModel.IsDishDetailVisible);
        await LoadAddFoodSheetAsync();

        if (NutritionMealEntryHandoff.CanCloseChooser(
                _viewModel.IsMealEditorVisible,
                _viewModel.IsMealEntryModalVisible,
                editorPresented))
        {
            // Let the tap that chose the meal finish before the chooser disappears; otherwise the
            // touch can fall through to the editor that is now occupying the same screen.
            await Task.Yield();
            if (NutritionMealEntryHandoff.CanCloseChooser(
                    _viewModel.IsMealEditorVisible,
                    _viewModel.IsMealEntryModalVisible,
                    editorPresented))
            {
                _viewModel.CloseMealEntryCommand.Execute(null);
            }
        }
    }

    public async Task PrepareSheetsAsync()
    {
        await MealDetail.LoadIfNeededAsync(true);
        await DaySheet.LoadIfNeededAsync(true);
        await DishSheet.LoadIfNeededAsync(true);
        await LoadDeferredCardsAsync();
    }

    /// <summary>Loads the breakdown panel only when it is visible or has been loaded before.</summary>
    private async Task LoadBreakdownViewAsync()
    {
        if (!_viewModel.IsBreakdownModalVisible && !Breakdown.HasLazyViewLoaded)
            return;

        await Breakdown.LoadIfNeededAsync(_viewModel.IsBreakdownModalVisible);
        if (Breakdown.HasLazyViewLoaded && Breakdown.Content is BindableObject breakdownModal &&
            !ReferenceEquals(breakdownModal.BindingContext, _viewModel.Breakdown))
        {
            breakdownModal.BindingContext = _viewModel.Breakdown;
        }
    }

    /// <summary>
    /// Builds the add-food sheet for the state it shows. NM01: a sheet that fails to load is released back to an
    /// interactive page instead of leaving an invisible layer over it.
    /// </summary>
    private async Task LoadAddFoodSheetAsync()
    {
        if (_viewModel.AddFood is not { } addFood)
            return;

        try
        {
            AddFoodSheet.BindingContext = addFood;
            await AddFoodSheet.LoadIfNeededAsync(true);
            if (LoadedAddFoodSheet is not { } sheet)
                return;
            if (!ReferenceEquals(sheet.BindingContext, addFood))
                sheet.BindingContext = addFood;
            sheet.Dictation = _dictation;
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[NutritionPage] The add-food sheet could not load ({exception.GetType().Name}).");
            _viewModel.CloseMealEntryCommand.Execute(null);
        }
    }

    private FoodLogEntrySheet? LoadedAddFoodSheet =>
        AddFoodSheet.HasLazyViewLoaded ? AddFoodSheet.Content as FoodLogEntrySheet : null;

    /// <summary>Closes the open sheet before leaving the page.</summary>
    protected override bool OnBackButtonPressed()
    {
        if (_viewModel.IsDishDetailVisible)
        {
            _viewModel.CloseDishDetailCommand.Execute(null);
            return true;
        }

        if (_viewModel.IsDaySheetVisible)
        {
            _viewModel.CloseDaySheetCommand.Execute(null);
            return true;
        }

        if (_viewModel.IsMealDetailVisible)
        {
            _viewModel.CloseMealDetailCommand.Execute(null);
            return true;
        }

        if (_viewModel.IsSuggestionModalVisible)
        {
            _viewModel.CloseSuggestionModalCommand.Execute(null);
            return true;
        }

        if (_viewModel.IsBreakdownModalVisible)
        {
            _viewModel.CloseMicronutrientsModalCommand.Execute(null);
            return true;
        }

        if (_viewModel.IsMealEntryModalVisible)
        {
            _viewModel.CloseMealEntryCommand.Execute(null);
            return true;
        }

        if (!_viewModel.IsMealEditorVisible)
            return base.OnBackButtonPressed();

        if (_viewModel.IsFoodFinderVisible)
            _viewModel.MealEditorBackCommand.Execute(null);
        else
            _viewModel.ToggleMealEditorCommand.Execute(null);
        return true;
    }
}
