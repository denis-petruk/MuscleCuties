using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UI.Services.Navigation;

namespace MuscleCuties.UI.Pages.Workout;

/// <summary>
///     Archive of completed sessions, grouped by week.
/// </summary>
public partial class WorkoutHistoryPage : ContentPage
{
    private readonly WorkoutHistoryViewModel _viewModel;
    private readonly INavigationContextService _navigationContext;
    private int _appearanceVersion;
    private bool _hasPlayedEntry;

    /// <summary>Initializes the page and its view model.</summary>
    public WorkoutHistoryPage(WorkoutHistoryViewModel viewModel, INavigationContextService navigationContext)
    {
        _navigationContext = navigationContext;
        _viewModel = this.InitializeAndBind(InitializeComponent, viewModel);
        DetailSheet.SizeChanged += (_, _) => SizeSheet();
        SheetSurface.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(Padding)) SizeSheet();
            if (change.PropertyName is nameof(HeightRequest) or nameof(Padding)) FitSheetContent();
        };
    }

    /// <summary>The sheet pads its surface by what an open keyboard covers.</summary>
    private bool IsAboveKeyboard => SheetSurface.Padding.Bottom > 0;

    /// <summary>Gives the sheet its own calm height, or all the room under the status bar while she types.</summary>
    private void SizeSheet()
    {
        BottomSheetSizing.Apply(SheetSurface, DetailSheet.Height, IsAboveKeyboard
            ? BottomSheetSizing.MaximumSheetHeight
            : AppThemeResources.GetDouble("ModalSheetMaximumHeight"));

        // The strip below Save is for the home indicator, which an open keyboard covers.
        var padding = AppThemeResources.GetThickness("PresentationActionFooterPadding");
        SheetFooter.Padding = IsAboveKeyboard ? new Thickness(padding.Left, padding.Top, padding.Right, 0) : padding;
    }

    /// <summary>Keeps the sheet's content inside its surface, whose padding grows by what an open keyboard covers.</summary>
    private void FitSheetContent()
    {
        var height = SheetSurface.HeightRequest - SheetSurface.Padding.VerticalThickness;
        if (height > 0) SheetContent.HeightRequest = height;
    }

    /// <summary>Runs the shared entrance the first time the archive is shown.</summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (_hasPlayedEntry)
            return;

        _hasPlayedEntry = true;
        _ = PageEntryMotion.PlayAsync(PageRoot);
    }

    /// <summary>Loads the history when navigated to.</summary>
    protected override void OnNavigatedTo(NavigatedToEventArgs args)
    {
        base.OnNavigatedTo(args);
        var appearanceVersion = ++_appearanceVersion;
        var sessionId = _navigationContext.TryTake<Guid>(WorkoutHistoryViewModel.CompletedSessionContextKey, out var id)
            ? id : (Guid?)null;
        this.BeginPageLoad(() => _viewModel.InitializeAsync(sessionId), () => appearanceVersion == _appearanceVersion);
    }

    protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
    {
        _appearanceVersion++;
        _viewModel.Deactivate();
        base.OnNavigatedFrom(args);
    }

    /// <summary>Closes the open sheet before leaving the page.</summary>
    protected override bool OnBackButtonPressed()
    {
        if (_viewModel.IsDetailSheetVisible)
        {
            _viewModel.CloseSessionDetailCommand.Execute(null);
            return true;
        }

        return base.OnBackButtonPressed();
    }
}
