using System.Windows.Input;
using MuscleCuties.UI.Controls.Shared;

namespace MuscleCuties.UI.Controls.Injury;

/// <summary>
///     One injury answer chip: a selection cell with a label, the tap command and the selected
///     ink in one place, so body areas, statuses and clinician advice cannot drift apart.
/// </summary>
public partial class InjuryChoiceChip : ContentView
{
    public static readonly BindableProperty TextProperty = BindableProperty.Create(
        nameof(Text), typeof(string), typeof(InjuryChoiceChip), string.Empty);

    public static readonly BindableProperty IsSelectedProperty = BindableProperty.Create(
        nameof(IsSelected), typeof(bool), typeof(InjuryChoiceChip));

    public static readonly BindableProperty SelectCommandProperty = BindableProperty.Create(
        nameof(SelectCommand), typeof(ICommand), typeof(InjuryChoiceChip));

    public static readonly BindableProperty SelectCommandParameterProperty = BindableProperty.Create(
        nameof(SelectCommandParameter), typeof(object), typeof(InjuryChoiceChip));

    private IDisposable? _textSizeSubscription;

    public InjuryChoiceChip()
    {
        InitializeComponent();
        _textSizeSubscription = AccessibilityDecoration.SubscribeToTextSizeChanges(RefreshLabelTextSize);
    }

    /// <summary>
    ///     Re-applies both labels' fonts after a live text-size change. A chip inside an open sheet
    ///     otherwise keeps the scale it was created with until the sheet is rebuilt.
    /// </summary>
    private void RefreshLabelTextSize()
    {
        RefreshLabel(UnselectedLabel);
        RefreshLabel(SelectedLabel);
        InvalidateMeasure();
    }

    /// <summary>Forces the native label to resolve its font again at the current text size.</summary>
    private static void RefreshLabel(Label label)
    {
        label.Handler?.UpdateValue(nameof(ITextStyle.Font));
        label.InvalidateMeasure();
    }

    /// <summary>Stops watching text-size changes when the chip leaves its handler, and resumes on reuse.</summary>
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        if (Handler is null)
        {
            _textSizeSubscription?.Dispose();
            _textSizeSubscription = null;
        }
        else if (_textSizeSubscription is null)
        {
            _textSizeSubscription = AccessibilityDecoration.SubscribeToTextSizeChanges(RefreshLabelTextSize);
        }
    }

    /// <summary>The visible answer text.</summary>
    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>The item's selected flag.</summary>
    public bool IsSelected
    {
        get => (bool)GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    /// <summary>The owner's select command.</summary>
    public ICommand? SelectCommand
    {
        get => (ICommand?)GetValue(SelectCommandProperty);
        set => SetValue(SelectCommandProperty, value);
    }

    /// <summary>The answer this chip stands for.</summary>
    public object? SelectCommandParameter
    {
        get => GetValue(SelectCommandParameterProperty);
        set => SetValue(SelectCommandParameterProperty, value);
    }
}
