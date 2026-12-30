using MuscleCuties.Core.Models.Enums.Nutrition;
using System.ComponentModel;
using System.Diagnostics;
using MuscleCuties.UI.Controls.Nutrition;
using MuscleCuties.UI.Navigation;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UI.ViewModels.Nutrition;

namespace MuscleCuties.UI.Pages.Nutrition;

/// <summary>
///     Daily food diary: the week, the day's totals, its meals, water and notes.
/// </summary>
public partial class FoodLogPage : ContentPage, IQueryAttributable
{
    private const int EntrySheetDelayMilliseconds = 400;
    private readonly FoodLogViewModel _viewModel;
    private readonly IFoodSearchDictation _dictation;
    private Guid? _pendingEntry;
    private MealType? _pendingAddFood;

    /// <summary>Initializes the page and its view model.</summary>
    public FoodLogPage(FoodLogViewModel viewModel, IFoodSearchDictation dictation)
    {
        _dictation = dictation;
        _viewModel = this.InitializeAndBind(InitializeComponent, viewModel);
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.HydrationReminderSaved += (_, _) => _ = (Application.Current as App)?.RescheduleRemindersAsync();
        WeekRow.PropertyChanged += OnWeekRowChanged;
        WideWeekRow.PropertyChanged += OnWeekRowChanged;
        FillVisibleStrip();
    }

    /// <summary>Reads the entry the diary was opened for, so an edit request survives navigation into the page.</summary>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (NutritionNavigation.TryReadEntryId(query, out var entryId))
            _pendingEntry = entryId;
        if (NutritionNavigation.TryReadAddFood(query, out var mealType))
            _pendingAddFood = mealType;
        // An entry is saved by date, so the sheet is part of the page's first frame instead of waiting for the day.
        OpenPendingAddFood();
        // Both are one-time requests; left in place they replay when the diary is shown again.
        query.Clear();
    }

    /// <summary>Opens the requested sheet at once. The request stays when the diary is in error, for the reload to answer.</summary>
    private void OpenPendingAddFood()
    {
        if (_pendingAddFood is not MealType meal || _viewModel.IsLoadError)
            return;
        _pendingAddFood = null;
        // The sheet is visible when the call returns; what is still running fills its shelves and reports its own failure.
        _ = _viewModel.OpenAddFoodAsync(meal);
    }

    /// <summary>Follows the view model while the page is shown.</summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.Breakdown.PropertyChanged -= OnBreakdownPropertyChanged;
        _viewModel.Breakdown.PropertyChanged += OnBreakdownPropertyChanged;
        LoadVisibleSheets();
        _viewModel.ShowLoadedDay();
    }

    /// <summary>Stops the view model when the page goes away.</summary>
    protected override void OnDisappearing()
    {
        LoadedEntrySheet?.CancelVoice();
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.Breakdown.PropertyChanged -= OnBreakdownPropertyChanged;
        _viewModel.Deactivate();
        base.OnDisappearing();
    }

    /// <summary>Reloads the log when navigated to.</summary>
    protected override void OnNavigatedTo(NavigatedToEventArgs args)
    {
        base.OnNavigatedTo(args);
        this.BeginPageLoad(async () =>
        {
            await _viewModel.InitializeAsync();
            if (_pendingEntry is Guid id)
            {
                _pendingEntry = null;
                await _viewModel.OpenRecordAsync(id);
            }
            OpenPendingAddFood();
            await DayExtras.LoadIfNeededAsync(true);
        });
        // The hidden sheet follows once the day is drawn, so the first Add meal only has to show it.
        this.BeginDeferredLoad(async () =>
        {
            await Task.Delay(EntrySheetDelayMilliseconds);
            await _viewModel.PrepareAddFoodAsync(_viewModel.SuggestedAddMealType);
            await LoadEntrySheetAsync(true);
        });
    }

    /// <summary>Closes the open sheet before leaving the page.</summary>
    protected override bool OnBackButtonPressed()
    {
        if (_viewModel.Breakdown.IsVisible)
        {
            _viewModel.Breakdown.CloseCommand.Execute(null);
            return true;
        }

        if (_viewModel.IsEditModalVisible)
        {
            _viewModel.CloseEditModalCommand.Execute(null);
            return true;
        }

        return base.OnBackButtonPressed();
    }

    /// <summary>Builds the entry sheet in the same frame in which it is asked for.</summary>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FoodLogViewModel.IsEditModalVisible) && _viewModel.IsEditModalVisible)
            LoadVisibleSheets();
        if (e.PropertyName == nameof(FoodLogViewModel.IsHydrationExpanded) && _viewModel.IsHydrationExpanded)
            LoadVisibleSheets();
        if (e.PropertyName == nameof(FoodLogViewModel.IsDayPending) && _viewModel.IsDayAvailable)
            foreach (var figure in new[] { CaloriesFigure, ProteinFigure, CarbsFigure, FatFigure })
                _ = PageEntryMotion.FadeInAsync(figure);
    }

    private void OnBreakdownPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NutritionBreakdownPresenter.IsVisible))
            LoadVisibleSheets();
    }

    /// <summary>Builds a sheet the first time it is needed. Building them with the page delayed its first frame.</summary>
    private async void LoadVisibleSheets()
    {
        try
        {
            await LoadEntrySheetAsync(_viewModel.IsEditModalVisible);
            await BreakdownSheet.LoadIfNeededAsync(_viewModel.Breakdown.IsVisible);
            await HydrationSheet.LoadIfNeededAsync(_viewModel.IsHydrationExpanded);
            if (BreakdownSheet.HasLazyViewLoaded && BreakdownSheet.Content is BindableObject breakdown &&
                !ReferenceEquals(breakdown.BindingContext, _viewModel.Breakdown))
                breakdown.BindingContext = _viewModel.Breakdown;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[FoodLog] A sheet could not be built ({ex.GetType().Name}).");
        }
    }

    private async Task LoadEntrySheetAsync(bool isNeeded)
    {
        await EntrySheet.LoadIfNeededAsync(isNeeded);
        if (LoadedEntrySheet is { } sheet)
            sheet.Dictation = _dictation;
    }

    private FoodLogEntrySheet? LoadedEntrySheet => EntrySheet.HasLazyViewLoaded ? EntrySheet.Content as FoodLogEntrySheet : null;

    /// <summary>Gives cells to the week row that the text size shows; the hidden one stays empty.</summary>
    private void FillVisibleStrip()
    {
        BindableLayout.SetItemsSource(WeekRow, WeekRow.IsVisible ? _viewModel.DateStripDays : null);
        BindableLayout.SetItemsSource(WideWeekCells, WideWeekRow.IsVisible ? _viewModel.DateStripDays : null);
    }

    private void OnWeekRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IsVisible))
            FillVisibleStrip();
    }
}
