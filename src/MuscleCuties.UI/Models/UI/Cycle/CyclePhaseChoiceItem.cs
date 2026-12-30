using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;

namespace MuscleCuties.UI.Models.UI.Cycle;

/// <summary>One of the four phases on the page about a phase: a tap shows that phase in place.</summary>
public sealed partial class CyclePhaseChoiceItem : ObservableObject
{
    [ObservableProperty] private bool _isSelected;

    /// <summary>Takes the phase, its name and icon, and what a tap does with it.</summary>
    public CyclePhaseChoiceItem(CyclePhase phase, string name, string iconSource, Action<CyclePhase> select)
    {
        Phase = phase;
        Name = name;
        IconSource = iconSource;
        SelectCommand = new RelayCommand(() => select(phase));
    }

    /// <summary>The phase this choice shows.</summary>
    public CyclePhase Phase { get; }
    /// <summary>The localized phase name.</summary>
    public string Name { get; }
    /// <summary>The bundled phase illustration.</summary>
    public string IconSource { get; }
    /// <summary>Shows the phase on the page.</summary>
    public RelayCommand SelectCommand { get; }
}
