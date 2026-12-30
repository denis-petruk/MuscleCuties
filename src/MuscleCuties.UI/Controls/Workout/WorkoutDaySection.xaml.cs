using System.Windows.Input;
using MuscleCuties.UI.ViewModels.Workout;

namespace MuscleCuties.UI.Controls.Workout;

/// <summary>
///     One weekday card in the Train agenda: the day's header and every activity that shares it.
/// </summary>
public partial class WorkoutDaySection : ContentView
{
    public static readonly BindableProperty AgendaContextProperty =
        BindableProperty.Create(nameof(AgendaContext), typeof(WorkoutViewModel), typeof(WorkoutDaySection));

    public WorkoutViewModel? AgendaContext
    {
        get => (WorkoutViewModel?)GetValue(AgendaContextProperty);
        set => SetValue(AgendaContextProperty, value);
    }

    public static readonly BindableProperty OpenCommandProperty =
        BindableProperty.Create(nameof(OpenCommand), typeof(ICommand), typeof(WorkoutDaySection));

    public static readonly BindableProperty ToggleOptionalCommandProperty =
        BindableProperty.Create(nameof(ToggleOptionalCommand), typeof(ICommand), typeof(WorkoutDaySection));

    public static readonly BindableProperty ToggleEasierAlternativeCommandProperty =
        BindableProperty.Create(nameof(ToggleEasierAlternativeCommand), typeof(ICommand), typeof(WorkoutDaySection));

    public static readonly BindableProperty RescheduleCommandProperty =
        BindableProperty.Create(nameof(RescheduleCommand), typeof(ICommand), typeof(WorkoutDaySection));

    /// <summary>Initializes the day card declared in its XAML.</summary>
    public WorkoutDaySection()
    {
        InitializeComponent();
    }

    public ICommand? OpenCommand
    {
        get => (ICommand?)GetValue(OpenCommandProperty);
        set => SetValue(OpenCommandProperty, value);
    }

    public ICommand? ToggleOptionalCommand
    {
        get => (ICommand?)GetValue(ToggleOptionalCommandProperty);
        set => SetValue(ToggleOptionalCommandProperty, value);
    }

    public ICommand? ToggleEasierAlternativeCommand
    {
        get => (ICommand?)GetValue(ToggleEasierAlternativeCommandProperty);
        set => SetValue(ToggleEasierAlternativeCommandProperty, value);
    }

    public ICommand? RescheduleCommand
    {
        get => (ICommand?)GetValue(RescheduleCommandProperty);
        set => SetValue(RescheduleCommandProperty, value);
    }
}
