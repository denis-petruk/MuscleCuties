using MauiIcons.Core;
using MuscleCuties.UI.Services.Navigation;
using MuscleCuties.UI.ViewModels.Cycle;
using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;

namespace MuscleCuties.UI.Pages.Cycle;

/// <summary>The page about a cycle phase, opened from the Cycle tab for the phase she is in.</summary>
public partial class CyclePhaseDetailPage : ContentPage
{
    private readonly CyclePhaseDetailViewModel _viewModel;
    private readonly CyclePhase _phase;
    private bool _isLoadStarted;

    /// <summary>Takes the phase the page was opened for, so its first frame is already about that phase.</summary>
    public CyclePhaseDetailPage(
        CyclePhaseDetailViewModel vm,
        INavigationContextService navigationContext)
    {
        var started = Stopwatch.GetTimestamp();
        this.InitializeWithTiming(InitializeComponent);
        _ = new MauiIcon();
        if (navigationContext.TryTake<CyclePhase>("phase", out var phase))
            _phase = phase;
        vm.Show(_phase);
        this.BindWithTiming(vm, started);
        _viewModel = vm;
    }

    /// <summary>Loads the estimated days once; a phase she picked meanwhile stays.</summary>
    protected override void OnNavigatedTo(NavigatedToEventArgs args)
    {
        base.OnNavigatedTo(args);

        if (_isLoadStarted)
            return;

        _isLoadStarted = true;
        this.BeginPageLoad(() => _viewModel.LoadAsync(_phase));
    }
}
