namespace MuscleCuties.UI.Controls.Nutrition;

/// <summary>What today adds up to: calories, macros and every tracked nutrient, eaten and planned.</summary>
public partial class DaySheetModal : AnimatedModalView
{
    /// <summary>Initializes the modal declared in its XAML.</summary>
    public DaySheetModal()
    {
        InitializeComponent();
    }

    /// <summary>Sizes the sheet to fill its host.</summary>
    protected override SheetSizing SheetSizingPolicy => SheetSizing.Fill;
}
