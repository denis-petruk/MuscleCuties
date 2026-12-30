using System.Collections;
using System.Globalization;
using System.Windows.Input;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>An app-styled number field that opens one value column. Tapping a value chooses it and closes.</summary>
public partial class ThemedNumberPicker : ContentView
{
    private IReadOnlyList<OptionColumnItem> _items = [];

    public static readonly BindableProperty ValueProperty = BindableProperty.Create(
        nameof(Value),
        typeof(int),
        typeof(ThemedNumberPicker),
        0,
        BindingMode.TwoWay,
        propertyChanged: OnValueChanged);

    public static readonly BindableProperty ItemsSourceProperty = BindableProperty.Create(
        nameof(ItemsSource),
        typeof(IEnumerable),
        typeof(ThemedNumberPicker),
        propertyChanged: OnItemsSourceChanged);

    public static readonly BindableProperty PlaceholderProperty = BindableProperty.Create(
        nameof(Placeholder),
        typeof(string),
        typeof(ThemedNumberPicker),
        string.Empty,
        propertyChanged: OnTextChanged);

    public static readonly BindableProperty DescriptionProperty = BindableProperty.Create(
        nameof(Description),
        typeof(string),
        typeof(ThemedNumberPicker),
        string.Empty,
        propertyChanged: OnDescriptionChanged);

    public static readonly BindableProperty FieldAutomationIdProperty = BindableProperty.Create(
        nameof(FieldAutomationId),
        typeof(string),
        typeof(ThemedNumberPicker),
        string.Empty);

    public static readonly BindableProperty UnitProperty = BindableProperty.Create(
        nameof(Unit),
        typeof(string),
        typeof(ThemedNumberPicker),
        string.Empty,
        propertyChanged: OnTextChanged);

    public static readonly BindableProperty StartValueProperty = BindableProperty.Create(
        nameof(StartValue),
        typeof(int),
        typeof(ThemedNumberPicker),
        0);

    public static readonly BindableProperty ShowsZeroProperty = BindableProperty.Create(
        nameof(ShowsZero),
        typeof(bool),
        typeof(ThemedNumberPicker),
        false,
        propertyChanged: OnTextChanged);

    public static readonly BindableProperty IsOpenProperty = BindableProperty.Create(
        nameof(IsOpen),
        typeof(bool),
        typeof(ThemedNumberPicker),
        false,
        propertyChanged: OnIsOpenChanged);

    /// <summary>Raised when the open card is shown.</summary>
    public event EventHandler? Opened;

    /// <summary>Initializes the number picker declared in its XAML.</summary>
    public ThemedNumberPicker()
    {
        ToggleCommand = new Command(() =>
        {
            if (IsEnabled)
                IsOpen = !IsOpen;
        });
        InitializeComponent();
        VerticalOptions = LayoutOptions.Start;
        ValueColumn.Picked += OnValuePicked;
    }

    /// <summary>The chosen number; zero means unanswered and shows the placeholder.</summary>
    public int Value
    {
        get => (int)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>The allowed numbers.</summary>
    public IEnumerable? ItemsSource
    {
        get => (IEnumerable?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    /// <summary>The hint shown while no number is chosen.</summary>
    public string Placeholder
    {
        get => (string)GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }

    /// <summary>The accessible name of the field.</summary>
    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    /// <summary>The test hook for the field button.</summary>
    public string FieldAutomationId
    {
        get => (string)GetValue(FieldAutomationIdProperty);
        set => SetValue(FieldAutomationIdProperty, value);
    }

    /// <summary>The unit shown after the number, such as "cm".</summary>
    public string Unit
    {
        get => (string)GetValue(UnitProperty);
        set => SetValue(UnitProperty, value);
    }

    /// <summary>The value the column opens on while nothing is chosen; it is a position, never an answer.</summary>
    public int StartValue
    {
        get => (int)GetValue(StartValueProperty);
        set => SetValue(StartValueProperty, value);
    }

    /// <summary>True when zero is an answer rather than "not chosen yet", such as the inches of 5 ft 0 in.</summary>
    public bool ShowsZero
    {
        get => (bool)GetValue(ShowsZeroProperty);
        set => SetValue(ShowsZeroProperty, value);
    }

    /// <summary>True while the value column is open.</summary>
    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    /// <summary>The value as shown in the closed field, or the placeholder while unanswered.</summary>
    public string SelectedText
    {
        get
        {
            if (!HasSelection)
                return Placeholder;

            var number = Value.ToString(CultureInfo.CurrentCulture);
            return string.IsNullOrEmpty(Unit) ? number : $"{number} {Unit}";
        }
    }

    /// <summary>True when a value is chosen.</summary>
    public bool HasSelection => Value > 0 || ShowsZero;

    /// <summary>The spoken field name with the current value.</summary>
    public string AccessibilityText => string.IsNullOrEmpty(Description) ? SelectedText : $"{Description}. {SelectedText}";

    /// <summary>Opens or closes the value card.</summary>
    public ICommand ToggleCommand { get; }

    private static void OnItemsSourceChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var picker = (ThemedNumberPicker)bindable;
        picker._items = newValue is IEnumerable values
            ? [.. values.OfType<int>().Select(value => new OptionColumnItem(value, value.ToString(CultureInfo.CurrentCulture)))]
            : [];
        picker.RefreshColumn();
    }

    private static void OnValueChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var picker = (ThemedNumberPicker)bindable;
        picker.RefreshField();
        picker.RefreshColumn();
    }

    private static void OnTextChanged(BindableObject bindable, object oldValue, object newValue) =>
        ((ThemedNumberPicker)bindable).RefreshField();

    private static void OnDescriptionChanged(BindableObject bindable, object oldValue, object newValue) =>
        ((ThemedNumberPicker)bindable).OnPropertyChanged(nameof(AccessibilityText));

    private static void OnIsOpenChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var picker = (ThemedNumberPicker)bindable;
        if (newValue is true)
        {
            picker.RefreshColumn();
            picker.ValueColumn.CentreOn(picker.HasSelection ? picker.Value : picker.StartValue);
            picker.Opened?.Invoke(picker, EventArgs.Empty);
            PickerScroll.BringIntoView(picker, () => picker.IsOpen);
            return;
        }

        PickerScroll.KeepInView(picker);
    }

    private void OnValuePicked(object? sender, int value)
    {
        Value = value;
        IsOpen = false;
    }

    private void RefreshField()
    {
        OnPropertyChanged(nameof(SelectedText));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(AccessibilityText));
        FieldLabel.SetDynamicResource(Label.TextColorProperty, HasSelection ? "AdaptiveInk" : "AdaptiveMuted");
    }

    /// <summary>The column is filled only while it is open, so a closed field costs the page nothing.</summary>
    private void RefreshColumn()
    {
        if (IsOpen)
            ValueColumn.Update(_items, HasSelection ? Value : null);
    }
}
