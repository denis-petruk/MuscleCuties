namespace MuscleCuties.UI.Controls.Workout;

/// <summary>
///     Confirms abandoning the active session. It uses the shared modal frame like the pain sheet, so
///     focus and the screen reader stay inside it and its close, backdrop and Keep going all dismiss it.
/// </summary>
public partial class WorkoutAbandonSheet : AnimatedModalView
{
    /// <summary>Initializes the sheet declared in its XAML.</summary>
    public WorkoutAbandonSheet()
    {
        InitializeComponent();
    }

    /// <summary>Sizes the sheet to its content.</summary>
    protected override SheetSizing SheetSizingPolicy => SheetSizing.ContentFit;
}
