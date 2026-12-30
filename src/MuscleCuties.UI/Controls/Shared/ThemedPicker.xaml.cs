using System.Collections;
using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using MuscleCuties.UI.Models.UI.Common;
using MuscleCuties.UI.Services.Localization;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>An app-styled picker that shows its choices in a warm card instead of the native iOS wheel.</summary>
public partial class ThemedPicker : ContentView
{
    public static readonly BindableProperty ItemsSourceProperty = BindableProperty.Create(
        nameof(ItemsSource),
        typeof(IEnumerable),
        typeof(ThemedPicker),
        propertyChanged: OnItemsSourceChanged);

    public static readonly BindableProperty SelectedItemProperty = BindableProperty.Create(
        nameof(SelectedItem),
        typeof(object),
        typeof(ThemedPicker),
        defaultBindingMode: BindingMode.TwoWay,
        propertyChanged: OnSelectedItemChanged);

    public static readonly BindableProperty FieldDescriptionProperty = BindableProperty.Create(
        nameof(FieldDescription),
        typeof(string),
        typeof(ThemedPicker),
        string.Empty,
        propertyChanged: OnFieldDescriptionChanged);

    public static readonly BindableProperty FieldAutomationIdProperty = BindableProperty.Create(
        nameof(FieldAutomationId),
        typeof(string),
        typeof(ThemedPicker),
        string.Empty);

    public static readonly BindableProperty PlaceholderProperty = BindableProperty.Create(
        nameof(Placeholder),
        typeof(string),
        typeof(ThemedPicker),
        string.Empty,
        propertyChanged: OnPlaceholderChanged);

    /// <summary>The item property that carries the visible label, for items that do not implement
    /// <see cref="ILabeledOption" /> (for example <c>DisplayText</c>). Empty uses the interface or ToString.</summary>
    public static readonly BindableProperty ItemLabelPathProperty = BindableProperty.Create(
        nameof(ItemLabelPath),
        typeof(string),
        typeof(ThemedPicker),
        string.Empty,
        propertyChanged: OnItemLabelPathChanged);

    /// <summary>Text shown inside the open card when there are no options yet, so the card never opens blank.</summary>
    public static readonly BindableProperty EmptyTextProperty = BindableProperty.Create(
        nameof(EmptyText),
        typeof(string),
        typeof(ThemedPicker),
        string.Empty);

    public static readonly BindableProperty IsPlainProperty = BindableProperty.Create(
        nameof(IsPlain),
        typeof(bool),
        typeof(ThemedPicker),
        false);

    public static readonly BindableProperty IsOpenProperty = BindableProperty.Create(
        nameof(IsOpen),
        typeof(bool),
        typeof(ThemedPicker),
        false,
        propertyChanged: OnIsOpenChanged);

    /// <summary>Raised when this picker opens, so a page can close any other open picker.</summary>
    public event EventHandler? Opened;

    /// <summary>Initializes the picker declared in its XAML.</summary>
    public ThemedPicker()
    {
        // Set before InitializeComponent: the XAML bindings read these once at load, and a null command
        // made every tap a no-op.
        ToggleCommand = new Command(() =>
        {
            if (IsEnabled)
                IsOpen = !IsOpen;
        });
        SelectCommand = new Command<object>(parameter =>
        {
            if (parameter is ThemedPickerItem item)
            {
                SelectedItem = item.Option;
            }
            IsOpen = false;
        });
        InitializeComponent();
        VerticalOptions = LayoutOptions.Start;
    }

    /// <summary>The choices; every item implements <see cref="ILabeledOption" /> or has the label at <see cref="ItemLabelPath" />.</summary>
    public IEnumerable? ItemsSource
    {
        get => (IEnumerable?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    /// <summary>The chosen option object, kept in two-way sync with the page.</summary>
    public object? SelectedItem
    {
        get => GetValue(SelectedItemProperty);
        set => SetValue(SelectedItemProperty, value);
    }

    /// <summary>The accessible name of the field.</summary>
    public string FieldDescription
    {
        get => (string)GetValue(FieldDescriptionProperty);
        set => SetValue(FieldDescriptionProperty, value);
    }

    /// <summary>The test hook for the field button.</summary>
    public string FieldAutomationId
    {
        get => (string)GetValue(FieldAutomationIdProperty);
        set => SetValue(FieldAutomationIdProperty, value);
    }

    /// <summary>The hint text shown while no option is chosen.</summary>
    public string Placeholder
    {
        get => (string)GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }

    /// <summary>The item property that carries the visible label; empty uses the interface or ToString.</summary>
    public string ItemLabelPath
    {
        get => (string)GetValue(ItemLabelPathProperty);
        set => SetValue(ItemLabelPathProperty, value);
    }

    /// <summary>Text shown inside the open card when there are no options yet.</summary>
    public string EmptyText
    {
        get => (string)GetValue(EmptyTextProperty);
        set => SetValue(EmptyTextProperty, value);
    }

    /// <summary>True when the open card has option rows to show.</summary>
    public bool HasOptionItems => OptionItems.Count > 0;

    /// <summary>True when the open card must show its empty message instead of rows.</summary>
    public bool HasNoOptionItems => OptionItems.Count == 0;

    /// <summary>True inside a ruled list: the field is a plain row like its neighbours, without its own frame.</summary>
    public bool IsPlain
    {
        get => (bool)GetValue(IsPlainProperty);
        set => SetValue(IsPlainProperty, value);
    }

    /// <summary>True while the option card is open.</summary>
    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    /// <summary>The label shown in the closed field, or the placeholder when nothing is chosen.</summary>
    public string SelectedLabel
    {
        get
        {
            var label = SelectedItem is null ? string.Empty : ResolveLabel(SelectedItem, ItemLabelPath);
            return string.IsNullOrEmpty(label) ? Placeholder : label;
        }
    }

    /// <summary>True when an option is chosen, so the list can tell a value from the placeholder tint.</summary>
    public bool HasSelection => SelectedItem is not null;

    /// <summary>The field's spoken name, with the current value, since the visual label is hidden.</summary>
    public string FieldAccessibilityDescription
    {
        get
        {
            var selected = SelectedLabel;
            if (UiTextCatalog.HasKey(selected))
                selected = UiTextCatalog.Get(selected);
            else
                selected = UiTextCatalog.TranslateRuntimeText(selected);

            return string.IsNullOrEmpty(FieldDescription) ? selected : $"{FieldDescription}. {selected}";
        }
    }

    /// <summary>The option rows the open card shows.</summary>
    public ObservableCollection<ThemedPickerItem> OptionItems { get; } = [];

    /// <summary>The field frame above the option list, used to fit the open list to the panel.</summary>
    internal VisualElement TriggerSurface => TriggerBorder;

    /// <summary>The scrolling container of the open option list.</summary>
    internal ScrollView OptionsScrollView => OptionsScroll;

    /// <summary>Opens or closes the option card.</summary>
    public ICommand ToggleCommand { get; }

    /// <summary>Chooses an option row and closes the card.</summary>
    public ICommand SelectCommand { get; }

    /// <summary>Reads the visible label from an option object.</summary>
    internal static string ResolveLabel(object? option, string labelPath)
    {
        if (option is null)
            return string.Empty;

        if (!string.IsNullOrEmpty(labelPath))
        {
            var property = option.GetType().GetProperty(labelPath);
            if (property?.GetValue(option) is string text)
                return text;
        }

        if (option is ILabeledOption labeled)
            return labeled.Label;

        return option.ToString() ?? string.Empty;
    }

    private static void OnItemsSourceChanged(BindableObject bindable, object oldValue, object newValue) =>
        ((ThemedPicker)bindable).RebuildOptionItems();

    private static void OnFieldDescriptionChanged(BindableObject bindable, object oldValue, object newValue) =>
        ((ThemedPicker)bindable).OnPropertyChanged(nameof(FieldAccessibilityDescription));

    private static void OnPlaceholderChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var picker = (ThemedPicker)bindable;
        picker.OnPropertyChanged(nameof(SelectedLabel));
        picker.OnPropertyChanged(nameof(FieldAccessibilityDescription));
    }

    private static void OnItemLabelPathChanged(BindableObject bindable, object oldValue, object newValue) =>
        ((ThemedPicker)bindable).RebuildOptionItems();

    private static void OnIsOpenChanged(BindableObject bindable, object oldValue, object newValue)
    {
        if (newValue is true)
        {
            var picker = (ThemedPicker)bindable;
            picker.Opened?.Invoke(picker, EventArgs.Empty);
            PickerScroll.BringIntoView(picker, () => picker.IsOpen);
            return;
        }

        if (bindable is VisualElement control)
            PickerScroll.KeepInView(control);
    }

    private static void OnSelectedItemChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var picker = (ThemedPicker)bindable;
        picker.OnPropertyChanged(nameof(SelectedLabel));
        picker.OnPropertyChanged(nameof(HasSelection));
        picker.OnPropertyChanged(nameof(FieldAccessibilityDescription));
        picker.RefreshSelection();
    }

    private void RebuildOptionItems()
    {
        OptionItems.Clear();
        if (ItemsSource is not null)
        {
            foreach (var option in ItemsSource)
            {
                if (option is null)
                    continue;
                OptionItems.Add(new ThemedPickerItem(option, ResolveLabel(option, ItemLabelPath)));
            }
        }
        RefreshSelection();
        OnPropertyChanged(nameof(HasOptionItems));
        OnPropertyChanged(nameof(HasNoOptionItems));
    }

    private void RefreshSelection()
    {
        foreach (var item in OptionItems)
        {
            item.IsSelected = Equals(item.Option, SelectedItem);
        }
    }
}

/// <summary>One row of the themed picker's open card.</summary>
public sealed partial class ThemedPickerItem : ObservableObject
{
    /// <summary>Wraps one labeled choice with its visible label.</summary>
    public ThemedPickerItem(object option, string label)
    {
        Option = option;
        Label = label;
    }

    /// <summary>The choice this row shows.</summary>
    public object Option { get; }

    /// <summary>The visible label.</summary>
    public string Label { get; }

    /// <summary>True when this row is the chosen option.</summary>
    [ObservableProperty]
    private bool _isSelected;
}
