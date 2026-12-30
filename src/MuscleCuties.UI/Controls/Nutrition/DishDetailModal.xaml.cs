namespace MuscleCuties.UI.Controls.Nutrition;

/// <summary>The recipe of one planned meal: amounts, sides, spices and steps, with logging as the main action.</summary>
public partial class DishDetailModal : AnimatedModalView
{
    /// <summary>Initializes the modal declared in its XAML.</summary>
    public DishDetailModal()
    {
        InitializeComponent();
    }

    /// <summary>Sizes the sheet to fill its host.</summary>
    protected override SheetSizing SheetSizingPolicy => SheetSizing.Fill;
}
