namespace MuscleCuties.UI.Controls.Cycle;

/// <summary>
///     Past cycles: the month calendar, the completed cycles and the two corrections for today.
/// </summary>
public partial class CyclePastCyclesSheet : AnimatedModalView
{
    /// <summary>Initializes the sheet declared in its XAML.</summary>
    public CyclePastCyclesSheet()
    {
        InitializeComponent();
    }

    /// <summary>Fills the host below the dimmed strip, so the calendar is on screen without scrolling.</summary>
    protected override SheetSizing SheetSizingPolicy => SheetSizing.Fill;
}
