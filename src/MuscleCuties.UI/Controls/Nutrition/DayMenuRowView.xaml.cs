using System.Windows.Input;

namespace MuscleCuties.UI.Controls.Nutrition;

/// <summary>One meal of today's menu: the dish opens its recipe, the check logs it. Used on the page and on Add meal.</summary>
public partial class DayMenuRowView : ContentView
{
    /// <summary>Backs <see cref="OpenCommand"/>.</summary>
    public static readonly BindableProperty OpenCommandProperty =
        BindableProperty.Create(nameof(OpenCommand), typeof(ICommand), typeof(DayMenuRowView));

    /// <summary>Backs <see cref="CheckCommand"/>.</summary>
    public static readonly BindableProperty CheckCommandProperty =
        BindableProperty.Create(nameof(CheckCommand), typeof(ICommand), typeof(DayMenuRowView));

    /// <summary>Initializes the row declared in its XAML.</summary>
    public DayMenuRowView()
    {
        InitializeComponent();
    }

    /// <summary>Runs with the row when the dish is tapped.</summary>
    public ICommand? OpenCommand
    {
        get => (ICommand?)GetValue(OpenCommandProperty);
        set => SetValue(OpenCommandProperty, value);
    }

    /// <summary>Runs with the row when the check is tapped.</summary>
    public ICommand? CheckCommand
    {
        get => (ICommand?)GetValue(CheckCommandProperty);
        set => SetValue(CheckCommandProperty, value);
    }
}
