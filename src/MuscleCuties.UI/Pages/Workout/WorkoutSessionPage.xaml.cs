using System.ComponentModel;
using MuscleCuties.UI.Controls.Shared;
using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UI.Services.Navigation;
using MuscleCuties.UI.ViewModels.Workout;
using WorkoutViewModel = MuscleCuties.UI.ViewModels.Workout.WorkoutViewModel;

namespace MuscleCuties.UI.Pages.Workout;

/// <summary>
///     Live session page: sets, reps, optional exercises, and completion.
/// </summary>
public partial class WorkoutSessionPage : ContentPage
{
    private readonly INavigationContextService _navigationContext;
    private readonly WorkoutSessionViewModel _viewModel;
    private readonly WorkoutViewModel _workoutViewModel;
    private int? _loadedWorkoutDayId;
    private ReadySessionRoute? _readySession;
    private WorkoutOpening? _opening;
    private int _workoutDayId;
    private string? _activityTag;
    private int _appearanceVersion;
    private bool _hasPlayedEntry;
    private bool _initialLoadPending;
    private bool _completionRevealed;
    private View? _shownTodayResult;
    private double _tallestHeight;
    private bool _keyboardOpen;
    private AdaptiveFooterPlacement? _footerPlacement;
    private IDisposable? _titleCap;
    private readonly ThemeChangeObserver _themeObserver;

    /// <summary>Initializes the page with its view models and navigation context.</summary>
    public WorkoutSessionPage(
        WorkoutSessionViewModel vm,
        INavigationContextService navigationContext,
        WorkoutViewModel workoutViewModel)
    {
        this.InitializeWithTiming(InitializeComponent);
        // Under Reduce Motion "Set N done" shows its end state at once.
        vm.AnswerWithMotion = !MotionSettings.ReduceMotion;
        _navigationContext = navigationContext;
        _workoutViewModel = workoutViewModel;
        BindingContext = _viewModel = vm;
        _viewModel.SaveCelebrationRequested += OnSaveCelebrationRequested;
        _themeObserver = this.CreateThemeObserver(_ => _viewModel.RefreshThemeArt());
    }

    /// <summary>The keyboard shrinks the page by more than a hundred points. The pinned action bar gives
    /// that space back to the set rows: while it stayed, the scroll area collapsed to an empty band and
    /// the field being edited was nowhere on screen. The bar returns when the keyboard closes.</summary>
    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (width <= 0 || height <= 0)
            return;

        if (height > _tallestHeight)
            _tallestHeight = height;
        _keyboardOpen = _tallestHeight - height > 120;
        ShowExerciseFooter();
    }

    /// <summary>The live controls are on the page only while the workout runs: a paused workout has its own.</summary>
    private void ShowExerciseFooter() => ExerciseActionFooter.IsVisible = _viewModel.IsSessionRunning && !_keyboardOpen;

    /// <summary>Runs the shared entrance the first time the session is shown.</summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        _themeObserver.Attach();
        // The appearance may have changed while the page was off screen.
        _viewModel.RefreshThemeArt();
        // A long exercise name must not push the set inputs off the screen at large text sizes.
        _titleCap ??= CappedTextSize.Attach(
            ExerciseTitleLabel, "BloomFontSizeTitle", "BloomFontSizeTitle");
        _footerPlacement ??= AdaptiveFooterPlacement.Attach(
            new(ExerciseActionFooter, ExerciseFlowGrid, ExerciseContentStack, 4),
            new(SummaryActionFooter, SummaryGrid, SummaryContentStack, 1));
        // The known workout is drawn before the page slides in, not after the navigation has finished.
        LoadRequestedSession();
        if (_hasPlayedEntry)
            return;

        _hasPlayedEntry = true;
        _ = PageEntryMotion.PlayAsync(PageRoot);
    }

    /// <summary>Stops following the appearance while the page is off screen.</summary>
    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _themeObserver.Detach();
    }

    /// <summary>Reads the session it was opened for and loads it.</summary>
    protected override void OnNavigatedTo(NavigatedToEventArgs args)
    {
        base.OnNavigatedTo(args);
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        ShowExerciseFooter();
        if (Application.Current is App app)
        {
            app.WorkoutTimingSuspending -= OnWorkoutTimingSuspending;
            app.WorkoutTimingSuspending += OnWorkoutTimingSuspending;
            app.WorkoutTimingReturning -= OnWorkoutTimingReturning;
            app.WorkoutTimingReturning += OnWorkoutTimingReturning;
            app.WorkoutAccountDetaching -= _viewModel.DetachWorkoutAccount;
            app.WorkoutAccountDetaching += _viewModel.DetachWorkoutAccount;
        }

        LoadRequestedSession();
    }

    /// <summary>Takes the workout this page was opened for and loads it once per visit.</summary>
    private void LoadRequestedSession()
    {
        var appearanceVersion = _appearanceVersion;
        _navigationContext.TryTake<WorkoutOpening>("workoutOpening", out _opening);
        if (_navigationContext.TryTake<ReadySessionRoute>("readySession", out var route) && route is not null)
        {
            if (_readySession != route) _loadedWorkoutDayId = null;
            _readySession = route;
            _workoutDayId = route.DayId;
        }
        else if (_navigationContext.TryTake<int>("workoutDayId", out var workoutDayId))
        {
            _readySession = null;
            _workoutDayId = workoutDayId;
        }
        if (_navigationContext.TryTake<string>("workoutActivityTag", out var requestedActivityTag))
            _activityTag = requestedActivityTag;

#if DEBUG
        // A review run renders the summary from injected sample values. It never reads or writes a
        // session, so the screen can be checked without logging a workout into any database.
        if (Environment.GetEnvironmentVariable("MUSCLECUTIES_PREVIEW_SESSION_SUMMARY") == "1")
        {
            _viewModel.LoadPreviewSummary();
            return;
        }
#endif

        if (_workoutDayId == 0 || _loadedWorkoutDayId == _workoutDayId)
            return;

        _loadedWorkoutDayId = _workoutDayId;
        var activityTag = _activityTag;
        _initialLoadPending = true;
        var opening = _opening;
        async Task LoadAsync()
        {
            await _viewModel.LoadSession(_workoutDayId, activityTag, readyRoute: _readySession, opening: opening);
            if (appearanceVersion == _appearanceVersion)
            {
                _initialLoadPending = false;
                if (!_viewModel.HasError)
                    _activityTag = null;
            }
        }

        // A known workout is drawn right here, so the first frame already holds its exercises.
        if (_viewModel.HasCopyOf(_workoutDayId, _readySession, opening))
        {
            _initialLoadPending = false;
            _ = LoadAsync();
            return;
        }
        this.BeginPageLoad(LoadAsync, () => appearanceVersion == _appearanceVersion);
    }

    /// <summary>Saves the session timing before the page is left.</summary>
    protected override void OnNavigatingFrom(NavigatingFromEventArgs args)
    {
        _appearanceVersion++;
        var cancelledLoad = _viewModel.CancelPendingSessionLoad();
        if (_initialLoadPending || cancelledLoad)
        {
            _loadedWorkoutDayId = null;
            _initialLoadPending = false;
        }
        _ = _viewModel.SuspendTimingAsync();
        _footerPlacement?.Dispose();
        _footerPlacement = null;
        _titleCap?.Dispose();
        _titleCap = null;
        ModalAccessibilityScope.Release(this, MovementNoteOverlay);
        ModalAccessibilityScope.Release(this, PainReportOverlay);
        _viewModel.SaveCelebrationRequested -= OnSaveCelebrationRequested;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        if (Application.Current is App app)
        {
            app.WorkoutTimingSuspending -= OnWorkoutTimingSuspending;
            app.WorkoutTimingReturning -= OnWorkoutTimingReturning;
            app.WorkoutAccountDetaching -= _viewModel.DetachWorkoutAccount;
        }
        _workoutViewModel.Invalidate();
        base.OnNavigatingFrom(args);
    }

    /// <summary>Pauses the running timer while the page is away.</summary>
    private void OnWorkoutTimingSuspending(object? sender, EventArgs e) =>
        _ = _viewModel.SuspendForAppBackgroundAsync();

    /// <summary>Shows the rest that is left after the app comes back.</summary>
    private void OnWorkoutTimingReturning(object? sender, EventArgs e) =>
        _ = _viewModel.ReturnToForegroundAsync();

    /// <summary>Applies the session changes the view model reports.</summary>
    private async void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WorkoutSessionViewModel.CurrentExercise))
        {
            try
            {
                await MainThread.InvokeOnMainThreadAsync(() =>
                    ExerciseScrollView.ScrollToAsync(0, 0, animated: false));
            }
            catch (Exception exception)
            {
                Trace.WriteLine($"[WorkoutSessionPage] Resetting exercise scroll failed ({exception.GetType().Name}).");
            }
            return;
        }
        if (e.PropertyName == nameof(WorkoutSessionViewModel.IsSessionRunning))
        {
            MainThread.BeginInvokeOnMainThread(ShowExerciseFooter);
            return;
        }
        if (e.PropertyName == nameof(WorkoutSessionViewModel.IsPainReportVisible))
        {
            try
            {
                if (_viewModel.IsPainReportVisible) ModalAccessibilityScope.Acquire(this, PainReportOverlay);
                else ModalAccessibilityScope.Release(this, PainReportOverlay);
            }
            catch (Exception exception)
            {
                Trace.WriteLine($"[WorkoutSessionPage] Pain report focus update failed ({exception.GetType().Name}).");
            }
            return;
        }
        if (e.PropertyName == nameof(WorkoutSessionViewModel.IsMovementNoteOpen))
        {
            var isOpen = _viewModel.IsMovementNoteOpen;
            try
            {
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    if (isOpen)
                    {
                        // The editor covers the session, so the page behind it must leave the screen-reader tree.
                        ModalAccessibilityScope.Acquire(this, MovementNoteOverlay);
                        return;
                    }

                    ModalAccessibilityScope.Release(this, MovementNoteOverlay);
                    // A hidden editor can keep the keyboard up, so closing the note also gives the focus back.
                    MovementNoteEditor.Unfocus();
                });
            }
            catch (Exception exception)
            {
                Trace.WriteLine($"[WorkoutSessionPage] Movement note focus update failed ({exception.GetType().Name}).");
            }
            return;
        }
        if (e.PropertyName == nameof(WorkoutSessionViewModel.CurrentScreen) && !_viewModel.IsTimedSummary)
        {
            // Leaving the summary arms the reveal for the next visit.
            _completionRevealed = false;
            return;
        }
        if (e.PropertyName == nameof(WorkoutSessionViewModel.CurrentScreen) && _viewModel.IsSaveFailed)
        {
            MainThread.BeginInvokeOnMainThread(() => SemanticScreenReader.Default.Announce(SaveFailedTitle.Text));
            return;
        }
        // Both summary variants carry the mascot: a finished activity and one where exercises were skipped.
        // The load finishes under the busy overlay, so the reveal waits for the overlay to clear; animating
        // at the screen change itself played under the spinner and was already over when the summary showed.
        if (e.PropertyName is nameof(WorkoutSessionViewModel.CurrentScreen) or nameof(WorkoutSessionViewModel.IsBusy)
            && _viewModel.IsTimedSummary && !_viewModel.IsBusy)
        {
            if (_completionRevealed)
                return;
            _completionRevealed = true;
            try
            {
                await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    // The hero and the result tiles arrive together; every step ends on the resting value,
                    // so an interrupted run still leaves the screen final.
                    if (MotionSettings.ReduceMotion)
                    {
                        ResetCompletionReveal();
                    }
                    else
                    {
                        var riseDuration = (uint)AppThemeResources.GetDouble("UiMotionDuration300");
                        CompletionHero.Opacity = 0;
                        CompletionHero.TranslationY = AppThemeResources.GetDouble("UiSpaceCompact");
                        StrengthSummaryMetrics.Opacity = 0;
                        TimedSummaryMetrics.Opacity = 0;
                        // The numbers fade with the hero, so no frame of the summary is missing its result.
                        await Task.WhenAll(
                            CompletionHero.FadeToAsync(1, riseDuration, Easing.CubicOut),
                            CompletionHero.TranslateToAsync(0, 0, riseDuration, Easing.CubicOut),
                            StrengthSummaryMetrics.FadeToAsync(1, riseDuration, Easing.CubicOut),
                            TimedSummaryMetrics.FadeToAsync(1, riseDuration, Easing.CubicOut));
                    }
                });
            }
            catch (Exception exception)
            {
                Trace.WriteLine($"[WorkoutSessionPage] Completion transition failed ({exception.GetType().Name}).");
                MainThread.BeginInvokeOnMainThread(ResetCompletionReveal);
            }
            return;
        }
        if (e.PropertyName == nameof(WorkoutSessionViewModel.HasTodayAdjustmentMessage))
        {
            MainThread.BeginInvokeOnMainThread(RevealTodayResult);
            return;
        }
        if (e.PropertyName != nameof(WorkoutSessionViewModel.IsSwapPanelVisible))
            return;

        try
        {
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                await SwapPanelLazy.LoadIfNeededAsync(_viewModel.IsSwapPanelVisible);
            });
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[WorkoutSessionPage] Could not present swap panel ({exception.GetType().Name}).");
        }
    }

    /// <summary>Plays the 320 ms confirmed-save celebration once, only from the view model's save-success callback.
    /// The scale peak is 1.025; Reduce Motion leaves the trophy at rest.</summary>
    private void OnSaveCelebrationRequested(object? sender, EventArgs e)
    {
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                SavedTrophy.Scale = 1;
                if (MotionSettings.ReduceMotion)
                    return;
                SavedMark.Replay();
                await SavedTrophy.ScaleToAsync(1.025, 160, Easing.CubicOut);
                await SavedTrophy.ScaleToAsync(1, 160, Easing.CubicInOut);
            }
            catch (Exception exception)
            {
                Trace.WriteLine($"[WorkoutSessionPage] Save celebration failed ({exception.GetType().Name}).");
                SavedTrophy.Scale = 1;
            }
        });
    }

    /// <summary>Scrolls a new "for today" preview or its message into view: it appears under the buttons that
    /// asked for it, past the bottom edge.</summary>
    private async void RevealTodayResult()
    {
        var result = _viewModel.HasTodayAdjustmentPreview ? TodayPreview
            : _viewModel.HasTodayAdjustmentMessage ? (View)TodayMessage
            : null;
        if (result == _shownTodayResult) return;
        _shownTodayResult = result;
        if (result is null) return;
        try
        {
            // The block has no size until the next layout pass.
            await Task.Delay(50);
            await IntroScroll.ScrollToAsync(result, ScrollToPosition.MakeVisible, !MotionSettings.ReduceMotion);
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[WorkoutSessionPage] Showing today's preview failed ({exception.GetType().Name}).");
        }
    }

    /// <summary>Puts the completion block on its resting values, also when motion is off or a step throws.</summary>
    private void ResetCompletionReveal()
    {
        CompletionHero.Opacity = 1;
        CompletionHero.TranslationY = 0;
        StrengthSummaryMetrics.Opacity = 1;
        TimedSummaryMetrics.Opacity = 1;
    }

    /// <summary>Commits the effort slider's value once the drag ends, so the value is written once rather than on every</summary>
    /// movement.</summary>
    private void OnEffortDragCompleted(object? sender, EventArgs e)
    {
        if (sender is Slider { BindingContext: WorkoutExerciseItem exercise } slider)
            exercise.CommitEffortSliderValue(slider.Value);
    }

    /// <summary>Sends the optional-exercise change, skipping the call while busy or when the toggle matches what was</summary>
    /// already recorded.</summary>
    private async void OnOptionalExerciseToggled(object? sender, ToggledEventArgs e)
    {
        if (sender is not Microsoft.Maui.Controls.Switch { BindingContext: WorkoutExerciseItem exercise }) return;
        if (_viewModel.IsBusy || !exercise.ShouldInvokeOptionalApi()) return;
        try { await _viewModel.SaveOptionalExerciseAsync(exercise); }
        catch (Exception exception)
        {
            Trace.WriteLine($"[WorkoutSessionPage] Could not save optional exercise marker ({exception.GetType().Name}).");
        }
    }

    /// <summary>Updates the session when the optional set count changes.</summary>
    private async void OnOptionalSetsChanged(object? sender, ValueChangedEventArgs e)
    {
        if (sender is not Stepper { BindingContext: WorkoutExerciseItem exercise }) return;
        if (_viewModel.IsBusy || !exercise.ShouldInvokeOptionalApi()) return;
        try { await _viewModel.SaveOptionalExerciseAsync(exercise); }
        catch (Exception exception)
        {
            Trace.WriteLine($"[WorkoutSessionPage] Could not save optional set count ({exception.GetType().Name}).");
        }
    }

    /// <summary>Asks before leaving a running session.</summary>
    protected override bool OnBackButtonPressed()
    {
        _ = _viewModel.BackCommand.ExecuteAsync(null);
        return true;
    }
}
