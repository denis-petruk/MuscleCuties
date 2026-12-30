using System.Windows.Input;

namespace MuscleCuties.UI.Controls.Workout;

/// <summary>One session of the week on Train, required or optional.</summary>
public partial class WeekSessionRow : ContentView
{
    /// <summary>What a tap runs, with the row's session as its parameter.</summary>
    public static readonly BindableProperty CommandProperty =
        BindableProperty.Create(nameof(Command), typeof(ICommand), typeof(WeekSessionRow));

    /// <summary>Builds the row declared in its XAML.</summary>
    public WeekSessionRow() => InitializeComponent();

    /// <summary>What a tap runs, with the row's session as its parameter.</summary>
    public ICommand? Command
    {
        get => (ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }
}
