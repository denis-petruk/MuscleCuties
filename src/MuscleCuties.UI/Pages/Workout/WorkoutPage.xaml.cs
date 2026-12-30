using System.ComponentModel;
#if IOS
using Foundation;
#endif
using MuscleCuties.UI.Controls.Injury;
using MuscleCuties.UI.Controls.Shared;
using MuscleCuties.UI.Services.Navigation;
using MuscleCuties.UI.ViewModels.Workout;

namespace MuscleCuties.UI.Pages.Workout;

/// <summary>
///     Train tab (B09): today's ready session, the week's session rows, the plan request and the injury log.
/// </summary>
public partial class WorkoutPage : ContentPage, ISheetHost
{
    private readonly ThemeChangeObserver _themeObserver;
    private readonly WorkoutViewModel _viewModel;
    private Task? _injuryModalLoadTask;
    private bool _hasPlayedEntry;
#if IOS
    private NSObject? _contentSizeObserver;
#endif

    /// <summary>Initializes the page with its view models and navigation context.</summary>
    public WorkoutPage(WorkoutViewModel vm)
    {
        var started = Stopwatch.GetTimestamp();
        this.InitializeWithTiming(InitializeComponent);
        _viewModel = vm;
        _themeObserver = this.CreateThemeObserver(vm.RefreshThemeColors);
        // Bind before the page is presented so PageLoadingOverlay (which
        // binds to IPageLoadAware on BindingContext) is active from the
        // first render, gating the page behind the async load.
        this.BindWithTiming(vm, started);
    }

    /// <summary>Watches the view model for injury modal changes.</summary>
    protected override void OnNavigatedTo(NavigatedToEventArgs args)
    {
        base.OnNavigatedTo(args);
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.WeekRowRefused -= OnWeekRowRefused;
        _viewModel.WeekRowRefused += OnWeekRowRefused;
        if (_viewModel.IsInjuryModalVisible)
            OnViewModelPropertyChanged(_viewModel,
                new PropertyChangedEventArgs(nameof(WorkoutViewModel.IsInjuryModalVisible)));
    }

    /// <summary>Starts the view model's work when the page appears.</summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (!_hasPlayedEntry)
        {
            _hasPlayedEntry = true;
            _ = PageEntryMotion.PlayAsync(PageRoot);
            FirstShowScroll.HoldTop(WorkoutAgendaList);
        }
        // A saved preference can invalidate the retained tab while it is off screen.
        // Loading on appearance makes the regenerated plan visible on return.
        _themeObserver.Attach();
        this.BeginPageLoad(async () =>
        {
            await _viewModel.LoadDataCommand.ExecuteAsync(null);
            // A theme change while this tab was off screen left the cached palette behind.
            _viewModel.RefreshThemeColors(PageLoadExtensions.IsDarkTheme());
        });
#if IOS
        _contentSizeObserver ??= NSNotificationCenter.DefaultCenter.AddObserver(
            new NSString("UIContentSizeCategoryDidChangeNotification"),
            _ => Dispatcher.Dispatch(() => { }));
#endif
    }

    /// <summary>Stops repainting while the tab is off screen; the next appearance re-attaches.</summary>
    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _themeObserver.Detach();
        _viewModel.ClearPlanChangeNote();
    }

    /// <summary>Releases the page when navigated away from.</summary>
    protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
    {
        _themeObserver.Detach();
        _viewModel.CancelPendingCompletedWorkoutOpen();
        _viewModel.CloseInjuryModalCommand.Execute(null);
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.WeekRowRefused -= OnWeekRowRefused;
#if IOS
        if (_contentSizeObserver is not null)
        {
            NSNotificationCenter.DefaultCenter.RemoveObserver(_contentSizeObserver);
            _contentSizeObserver = null;
        }
#endif
        base.OnNavigatedFrom(args);
    }

    /// <summary>Applies the injury modal changes the view model reports.</summary>
    private async void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(WorkoutViewModel.IsInjuryModalVisible))
            return;

        try
        {
            await MainThread.InvokeOnMainThreadAsync(UpdateInjuryModalAsync);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[WorkoutPage] Could not present injury modal ({ex.GetType().Name}).");
            _viewModel.CloseInjuryModalCommand.Execute(null);
        }
    }

    /// <summary>A row that cannot open says why; the action that helps, such as "Open injury log", comes into view and
    /// takes the screen reader's focus. Without such an action the reason itself is spoken.</summary>
    private void OnWeekRowRefused() => Dispatcher.Dispatch(async () =>
    {
        var action = WorkoutAgendaList.GetVisualTreeDescendants().OfType<Button>().FirstOrDefault(button =>
            ReferenceEquals(button.Command, _viewModel.ReadyPrimaryCommand) && IsShown(button));
        if (action is null)
        {
            var reason = _viewModel.TrainRows.Concat(_viewModel.OptionalTrainRows).FirstOrDefault(row => row.WeekRowNote.Length > 0)?.WeekRowNote;
            if (reason is not null) SemanticScreenReader.Default.Announce(reason);
            return;
        }

        var middle = WorkoutAgendaList.GetScrollPositionForElement(action, ScrollToPosition.Center);
        await WorkoutAgendaList.ScrollToAsync(0d, Math.Max(0d, middle.Y), !MotionSettings.ReduceMotion);
        action.SetSemanticFocus();
    });

    private static bool IsShown(VisualElement element)
    {
        for (Element? current = element; current is not null; current = current.Parent)
            if (current is VisualElement { IsVisible: false }) return false;
        return true;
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

    public async Task PrepareSheetsAsync()
    {
        await InjuryModalLazy.LoadIfNeededAsync(true);
        await UpdateInjuryModalAsync();
        ((AnimatedModalView)InjuryModalLazy.Content).BuildContent();
    }

    /// <summary>Closes the open sheet before leaving the page.</summary>
    protected override bool OnBackButtonPressed()
    {
        if (_viewModel.IsRescheduleModalVisible)
        {
            _viewModel.CloseRescheduleModalCommand.Execute(null);
            return true;
        }

        if (!_viewModel.IsInjuryModalVisible)
            return base.OnBackButtonPressed();

        _viewModel.CloseInjuryModalCommand.Execute(null);
        return true;
    }
}
