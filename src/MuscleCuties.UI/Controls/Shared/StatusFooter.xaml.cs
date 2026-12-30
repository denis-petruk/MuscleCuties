namespace MuscleCuties.UI.Controls.Shared;

/// <summary>
/// Busy indicator plus announced status line for an action footer. It binds to the inherited binding context, so a
/// page needs <c>IsBusy</c>, <c>StatusMessage</c> and <c>IsStatusError</c> on its view model and nothing else.
/// </summary>
public partial class StatusFooter : ContentView
{
    public static readonly BindableProperty BusyAccessibilityTextProperty =
        BindableProperty.Create(nameof(BusyAccessibilityText), typeof(string), typeof(StatusFooter));

    public static readonly BindableProperty ReportsSavesProperty =
        BindableProperty.Create(nameof(ReportsSaves), typeof(bool), typeof(StatusFooter), true);

    /// <summary>False where a good outcome is not a save, such as an opened mail draft; the line then has no check.</summary>
    public bool ReportsSaves
    {
        get => (bool)GetValue(ReportsSavesProperty);
        set => SetValue(ReportsSavesProperty, value);
    }

    /// <summary>An optional localized name for the operation indicated while the footer is busy.</summary>
    public string? BusyAccessibilityText
    {
        get => (string?)GetValue(BusyAccessibilityTextProperty);
        set => SetValue(BusyAccessibilityTextProperty, value);
    }

    /// <summary>Initializes the footer declared in its XAML.</summary>
    public StatusFooter()
    {
        InitializeComponent();
    }
}
