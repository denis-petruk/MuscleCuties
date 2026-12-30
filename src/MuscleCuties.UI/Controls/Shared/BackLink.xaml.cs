using System.Windows.Input;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>The one Back link of sub-pages, so its arrow, height and touch target are the same everywhere.</summary>
public partial class BackLink : ContentView
{
    public static readonly BindableProperty TextProperty = BindableProperty.Create(
        nameof(Text), typeof(string), typeof(BackLink), string.Empty);

    public static readonly BindableProperty HintProperty = BindableProperty.Create(
        nameof(Hint), typeof(string), typeof(BackLink));

    public static readonly BindableProperty CommandProperty = BindableProperty.Create(
        nameof(Command), typeof(ICommand), typeof(BackLink));

    /// <summary>Initializes the link declared in its XAML.</summary>
    public BackLink() => InitializeComponent();

    /// <summary>Where the link leads, also read out by the screen reader.</summary>
    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>Optional spoken explanation.</summary>
    public string? Hint
    {
        get => (string?)GetValue(HintProperty);
        set => SetValue(HintProperty, value);
    }

    public ICommand? Command
    {
        get => (ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }
}
