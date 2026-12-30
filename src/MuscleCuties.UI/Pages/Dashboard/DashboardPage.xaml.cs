using System.ComponentModel;
using MuscleCuties.UI.Controls.Dashboard;
using MuscleCuties.UI.Controls.Shared;
using MuscleCuties.UI.ViewModels.Dashboard;
using MuscleCuties.UI.ViewModels.Workout;

namespace MuscleCuties.UI.Pages.Dashboard;

/// <summary>
///     Today tab: readiness, targets, today's workout, nutrition, and the daily check-in sheet.
/// </summary>
public partial class DashboardPage : ContentPage, ISheetHost
{
    private readonly TaskCompletionSource _initialLoadCompleted =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly ThemeChangeObserver _themeObserver;
    private readonly DashboardViewModel _viewModel;
    private Task? _checkInModalLoadTask;
    private Task? _injuryModalLoadTask;
    private bool _hasPlayedEntry;
    private bool _hasOpenedAtTop;
    // Small, already bundled Day/Dusk clips. This is illustrative, never a workout recommendation.
    private string _loadingExercise = "bodyweight_squat";


    /// <summary>Takes its view model and the injury log it shares, watches theme changes, and binds before the page
    /// is presented.</summary>
    public DashboardPage(DashboardViewModel vm)
    {
        _viewModel = vm;
        _themeObserver = this.CreateThemeObserver(dark =>
        {
            _viewModel.RefreshThemeColors(dark);
            if (_viewModel.IsInitialLoadPending)
                SetLoadingExerciseTheme(dark);
        });
        // Under Reduce Motion the logged meal changes at once, with no drawn check held on the card.
        vm.AnswerWithMotion = !MotionSettings.ReduceMotion;
        this.InitializeAndBind(InitializeComponent, vm);
    }

    /// <summary>Completes when the dashboard's first load finishes.</summary>
    internal Task InitialLoadCompleted => _initialLoadCompleted.Task;

    /// <summary>Starts the view model's work when the page appears.</summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (_viewModel.IsInitialLoadPending)
        {
            _loadingExercise = Random.Shared.Next(3) switch
            {
                0 => "bodyweight_squat",
                1 => "floor_glute_bridge",
                _ => "standing_calf_raise"
            };
            SetLoadingExerciseTheme(PageLoadExtensions.IsDarkTheme());
        }
        if (!_hasPlayedEntry)
        {
            _hasPlayedEntry = true;
            _ = PageEntryMotion.PlayAsync(PageRoot);
        }
        _themeObserver.Attach();
        Trace.WriteLine("[Performance][DashboardPage] Page appeared; page loading queued.");
        this.BeginPageLoad(async () =>
        {
            try
            {
                await _viewModel.LoadDataCommand.ExecuteAsync(null);
                _viewModel.RefreshThemeColors(PageLoadExtensions.IsDarkTheme());
            }
            finally
            {
                _initialLoadCompleted.TrySetResult();
            }
        });
    }

    private void SetLoadingExerciseTheme(bool dark)
    {
        var stem = $"exercise_{_loadingExercise}_{(dark ? "dusk" : "day")}";
        LoadingExercise.LoopFile = $"{stem}_loop.mp4";
        LoadingExercise.PosterFile = $"{stem}_poster.png";
    }

    /// <summary>Refreshes the dashboard when navigated to.</summary>
    protected override void OnNavigatedTo(NavigatedToEventArgs args)
    {
        base.OnNavigatedTo(args);
        _viewModel.ReattachPropertyChanged(OnViewModelPropertyChanged);
        ApplyFirstEntryChrome();
    }

    /// <summary>Hides the tab bar under S45, and opens Today at its top the first time she can see it.</summary>
    private void ApplyFirstEntryChrome()
    {
        ModalTabBar.SetPageValue(this, !_viewModel.ShowFirstEntry);
        // Under S45 Today is hidden and its header is not laid out yet, so that does not count as shown.
        if (_viewModel.ShowFirstEntry)
            _hasOpenedAtTop = false;
        else if (!_hasOpenedAtTop)
        {
            _hasOpenedAtTop = true;
            FirstShowScroll.HoldTop(TodayScroll);
        }
    }

    /// <summary>Applies the dashboard changes the view model reports.</summary>
    private async void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DashboardViewModel.IsInitialLoadPending))
        {
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (_viewModel.IsInitialLoadPending)
                    SetLoadingExerciseTheme(PageLoadExtensions.IsDarkTheme());
            });
            return;
        }

        if (e.PropertyName == nameof(DashboardViewModel.ShowFirstEntry))
        {
            // S45 is a full screen without the tab bar.
            await MainThread.InvokeOnMainThreadAsync(ApplyFirstEntryChrome);
            return;
        }

        var isInjuryModal = e.PropertyName == nameof(DashboardViewModel.IsInjuryModalVisible);
        if (!isInjuryModal && e.PropertyName != nameof(DashboardViewModel.IsCheckInModalVisible))
            return;

        try
        {
            if (isInjuryModal)
                await MainThread.InvokeOnMainThreadAsync(UpdateInjuryModalAsync);
            else
                await MainThread.InvokeOnMainThreadAsync(UpdateCheckInModalAsync);
        }
        catch (Exception ex)
        {
            Trace.WriteLine(isInjuryModal
                ? $"[DashboardPage] Could not present injury modal ({ex.GetType().Name})."
                : $"[DashboardPage] Could not present check-in modal ({ex.GetType().Name}).");
            if (isInjuryModal)
                _viewModel.CloseInjuryModalCommand.Execute(null);
            else
                _viewModel.CloseCheckInModalCommand.Execute(null);
        }
    }

    /// <summary>Loads and shows the injury modal through the shared helper, closing it again if it cannot be presented.</summary>
    private Task UpdateInjuryModalAsync() =>
        PageLoadExtensions.UpdateInjuryModalAsync(
            InjuryModalLazy,
            () => _injuryModalLoadTask,
            task => _injuryModalLoadTask = task,
            _viewModel.IsInjuryModalVisible,
            _viewModel.InjuryLogVm,
            _viewModel.CloseInjuryModalCommand);

    /// <summary>Loads and shows the check-in modal only once it is needed or already loaded, so the dashboard does not
    /// pay for it on first paint.</summary>
    private async Task UpdateCheckInModalAsync()
    {
        if (!_viewModel.IsCheckInModalVisible && !CheckInModalLazy.HasLazyViewLoaded)
            return;

        if (_viewModel.IsCheckInModalVisible)
            try
            {
                await (_checkInModalLoadTask ??= CheckInModalLazy.LoadIfNeededAsync(true).AsTask());
            }
            catch
            {
                _checkInModalLoadTask = null;
                throw;
            }

        if (!CheckInModalLazy.HasLazyViewLoaded)
            return;

        var modal = (DailyCheckInModal)CheckInModalLazy.Content;
        var checkInVm = _viewModel.CheckInVm;
        if (modal.BindingContext != checkInVm)
            modal.BindingContext = checkInVm;
        modal.CloseCommand = _viewModel.CloseCheckInModalCommand;
        modal.IsOpen = _viewModel.IsCheckInModalVisible;
    }

    public async Task PrepareSheetsAsync()
    {
        await CheckInModalLazy.LoadIfNeededAsync(true);
        await UpdateCheckInModalAsync();
        ((AnimatedModalView)CheckInModalLazy.Content).BuildContent();
    }

    /// <summary>Stops the view model when the page goes away.</summary>
    protected override void OnDisappearing()
    {
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.CloseInjuryModalCommand.Execute(null);
        _viewModel.CloseCheckInModalCommand.Execute(null);
        _viewModel.CloseRestDayModalCommand.Execute(null);
        _themeObserver.Detach();
        base.OnDisappearing();
    }

    /// <summary>Releases the page when navigated away from.</summary>
    protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
    {
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        // Another tab, not a page pushed over Today: the first-entry page has been left.
        if (Navigation.NavigationStack.Count <= 1 && _viewModel.ShowFirstEntry)
            _viewModel.DismissFirstEntryCommand.Execute(null);
        base.OnNavigatedFrom(args);
    }

    /// <summary>Closes the open sheet before leaving the page.</summary>
    protected override bool OnBackButtonPressed()
    {
        if (PageLoadExtensions.TryCloseModalOnBack(_viewModel.ShowFirstEntry, _viewModel.DismissFirstEntryCommand))
            return true;

        if (PageLoadExtensions.TryCloseModalOnBack(_viewModel.IsInjuryModalVisible, _viewModel.CloseInjuryModalCommand))
            return true;

        if (PageLoadExtensions.TryCloseModalOnBack(_viewModel.IsCheckInModalVisible, _viewModel.CloseCheckInModalCommand))
            return true;

        if (PageLoadExtensions.TryCloseModalOnBack(_viewModel.IsRestDayModalVisible, _viewModel.CloseRestDayModalCommand))
            return true;

        return base.OnBackButtonPressed();
    }
}
