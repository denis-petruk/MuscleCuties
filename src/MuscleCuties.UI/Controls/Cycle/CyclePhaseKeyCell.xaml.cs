namespace MuscleCuties.UI.Controls.Cycle;

/// <summary>One cell of the B13 phase key. Its BindingContext is a <see cref="Models.UI.Cycle.CyclePhaseKeyItem"/>,
/// so the name and the day window wrap inside the cell instead of clipping a long localized phase name.</summary>
public partial class CyclePhaseKeyCell : ContentView
{
    /// <summary>Binds the cell and its visual tree.</summary>
    public CyclePhaseKeyCell()
    {
        InitializeComponent();
    }
}
