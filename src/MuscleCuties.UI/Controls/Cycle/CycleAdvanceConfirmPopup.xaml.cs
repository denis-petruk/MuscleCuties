namespace MuscleCuties.UI.Controls.Cycle;

/// <summary>
///     Confirms a manual phase advance in the app's own sheet instead of a platform alert.
/// </summary>
public partial class CycleAdvanceConfirmPopup : AnimatedModalView
{
    /// <summary>Initializes the popup declared in its XAML.</summary>
    public CycleAdvanceConfirmPopup()
    {
        InitializeComponent();
    }

    /// <summary>Sizes the popup to its content.</summary>
    protected override SheetSizing SheetSizingPolicy => SheetSizing.ContentFit;
}
