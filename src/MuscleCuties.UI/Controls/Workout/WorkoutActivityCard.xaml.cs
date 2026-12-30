using System.Windows.Input;

namespace MuscleCuties.UI.Controls.Workout;

/// <summary>
///     One planned or optional session row on the workout session page.
/// </summary>
public partial class WorkoutActivityCard : ContentView
{
    public static readonly BindableProperty ShowSummaryProperty =
        BindableProperty.Create(nameof(ShowSummary), typeof(bool), typeof(WorkoutActivityCard), true);

    public bool ShowSummary
    {
        get => (bool)GetValue(ShowSummaryProperty);
        set => SetValue(ShowSummaryProperty, value);
    }

    public static readonly BindableProperty OpenCommandProperty =
        BindableProperty.Create(nameof(OpenCommand), typeof(ICommand), typeof(WorkoutActivityCard));

    public static readonly BindableProperty CommandParameterProperty =
        BindableProperty.Create(nameof(CommandParameter), typeof(object), typeof(WorkoutActivityCard));

    public static readonly BindableProperty ToggleOptionalCommandProperty =
        BindableProperty.Create(nameof(ToggleOptionalCommand), typeof(ICommand), typeof(WorkoutActivityCard));

    public static readonly BindableProperty ToggleEasierAlternativeCommandProperty =
        BindableProperty.Create(nameof(ToggleEasierAlternativeCommand), typeof(ICommand), typeof(WorkoutActivityCard));

    public static readonly BindableProperty RescheduleCommandProperty =
        BindableProperty.Create(nameof(RescheduleCommand), typeof(ICommand), typeof(WorkoutActivityCard));

    /// <summary>Initializes the card declared in its XAML.</summary>
    public WorkoutActivityCard()
    {
        InitializeComponent();
    }

    public ICommand? OpenCommand
    {
        get => (ICommand?)GetValue(OpenCommandProperty);
        set => SetValue(OpenCommandProperty, value);
    }

    public object? CommandParameter
    {
        get => GetValue(CommandParameterProperty);
        set => SetValue(CommandParameterProperty, value);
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
