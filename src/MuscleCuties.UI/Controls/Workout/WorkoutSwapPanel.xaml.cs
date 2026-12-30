namespace MuscleCuties.UI.Controls.Workout;

/// <summary>
///     Sheet for swapping a planned exercise for an alternative.
/// </summary>
public partial class WorkoutSwapPanel : AnimatedModalView
{
    /// <summary>Initializes the panel declared in its XAML.</summary>
    public WorkoutSwapPanel()
    {
        InitializeComponent();
        SheetHeader.SizeChanged += (_, _) => FitBody();
        SheetFooter.SizeChanged += (_, _) => FitBody();
        SheetCandidateList.PropertyChanged += (_, changed) =>
        {
            if (changed.PropertyName == nameof(ItemsView.ItemsSource)) FitBody();
        };
    }

    /// <summary>Sizes the sheet to its content.</summary>
    protected override SheetSizing SheetSizingPolicy => SheetSizing.ContentFit;

    /// <summary>
    ///     Gives the body its one height: the standard one (shorter for a single alternative or none), or what header and footer leave of the sheet's
    ///     ceiling at accessibility text sizes, so the confirm action is never pushed off the screen.
    /// </summary>
    private void FitBody()
    {
        if (SheetHeader.Height <= 0 || SheetFooter.Height <= 0) return;
        var room = ResourceDouble("ModalSheetMaximumHeight", 640d) - SheetHeader.Height - SheetDivider.Height -
                   SheetFooter.Height;
        var standard = ResourceDouble("WorkoutSwapSheetBodyHeight", 340d);
        if ((SheetCandidateList.ItemsSource is System.Collections.ICollection { Count: 1 } ||
             BindingContext is ViewModels.Workout.WorkoutSessionViewModel { ShowSwapConfirm: false }) &&
            !AccessibilityDecoration.IsAccessibilityTextSize())
            standard = ResourceDouble("WorkoutSwapSheetSingleHeight", 190d);
        var height = Math.Clamp(room, 160d, standard);
        if (Math.Abs(SheetBody.HeightRequest - height) > 0.5) SheetBody.HeightRequest = height;
    }

    private static double ResourceDouble(string key, double fallback) =>
        Application.Current?.Resources.TryGetValue(key, out var value) == true && value is double number
            ? number
            : fallback;
}
