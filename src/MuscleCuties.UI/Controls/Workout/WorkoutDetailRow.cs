using MauiIcons.Core;
using MauiIcons.Fluent;
using Microsoft.Maui.Controls.Shapes;
using MuscleCuties.UI.Controls.Shared;

namespace MuscleCuties.UI.Controls.Workout;

/// <summary>
///     One labelled training detail, built in code: an icon and label with the value opposite them at reading
///     sizes, and the pair stacked at accessibility sizes, where neither half fits beside the other without
///     breaking inside a word. The arrangement is fixed in the constructor rather than during measure, because
///     the reader's text size is settled before the page is built.
/// </summary>
public sealed class WorkoutDetailRow : Border
{
    /// <summary>The Fluent glyph name shown before the label, resolved to the icon set's own enum.</summary>
    public static readonly BindableProperty RowGlyphProperty = BindableProperty.Create(
        nameof(RowGlyph),
        typeof(string),
        typeof(WorkoutDetailRow),
        string.Empty,
        propertyChanged: static (bindable, _, value) =>
        {
            if (value is string name && Enum.TryParse<FluentIcons>(name, out var glyph))
                ((WorkoutDetailRow)bindable)._icon.Icon = glyph;
        });

    /// <summary>The detail's name.</summary>
    public static readonly BindableProperty RowLabelProperty = BindableProperty.Create(
        nameof(RowLabel),
        typeof(string),
        typeof(WorkoutDetailRow),
        string.Empty,
        propertyChanged: static (bindable, _, value) => ((WorkoutDetailRow)bindable)._label.Text = value as string);

    /// <summary>The detail's value, already formatted for display.</summary>
    public static readonly BindableProperty RowValueProperty = BindableProperty.Create(
        nameof(RowValue),
        typeof(string),
        typeof(WorkoutDetailRow),
        string.Empty,
        propertyChanged: static (bindable, _, value) => ((WorkoutDetailRow)bindable)._value.Text = value as string);

    private readonly MauiIcon _icon = new();
    private readonly Label _label = new();
    private readonly HorizontalStackLayout _labelGroup = new();
    private readonly Grid _layout = new();
    private readonly Label _value = new();

    /// <summary>Builds the row and places its three parts.</summary>
    public WorkoutDetailRow()
    {
        Padding = new Thickness(14, 11);
        StrokeThickness = 0;
        StrokeShape = new RoundRectangle { CornerRadius = 14 };
        this.SetAppThemeColor(
            BackgroundColorProperty,
            AppThemeResources.GetRequired<Color>("SurfaceSunkenLight"),
            AppThemeResources.GetRequired<Color>("SurfaceSunkenDark"));

        _layout.ColumnSpacing = AppThemeResources.GetDouble("UiSpaceTight");
        _labelGroup.Spacing = AppThemeResources.GetDouble("UiSpaceTight");
        _labelGroup.VerticalOptions = LayoutOptions.Center;

        _icon.IconSize = AppThemeResources.GetDouble("UiDimension14");
        _icon.WidthRequest = AppThemeResources.GetDouble("UiDimension16");
        _icon.HeightRequest = AppThemeResources.GetDouble("UiDimension16");
        _icon.VerticalOptions = LayoutOptions.Center;
        _icon.SetDynamicResource(MauiIcon.IconColorProperty, "AdaptiveAction");

        ApplyStyle(_label, "MutedLabel");
        _label.LineBreakMode = LineBreakMode.WordWrap;
        _label.VerticalOptions = LayoutOptions.Center;

        ApplyStyle(_value, "WorkoutDetailValue");

        _labelGroup.Children.Add(_icon);
        _labelGroup.Children.Add(_label);
        _layout.Children.Add(_labelGroup);
        _layout.Children.Add(_value);
        Content = _layout;

        ApplyLayout();
    }

    /// <summary>The Fluent glyph name shown before the label.</summary>
    public string RowGlyph
    {
        get => (string)GetValue(RowGlyphProperty);
        set => SetValue(RowGlyphProperty, value);
    }

    /// <summary>The detail's name.</summary>
    public string RowLabel
    {
        get => (string)GetValue(RowLabelProperty);
        set => SetValue(RowLabelProperty, value);
    }

    /// <summary>The detail's value, already formatted for display.</summary>
    public string RowValue
    {
        get => (string)GetValue(RowValueProperty);
        set => SetValue(RowValueProperty, value);
    }

    private static void ApplyStyle(BindableObject target, string key)
    {
        if (Application.Current?.Resources.TryGetValue(key, out var style) == true && style is Style found)
            ((VisualElement)target).Style = found;
    }

    /// <summary>Places the pair: side by side at reading sizes, stacked at accessibility sizes, where the value
    /// lines up with the label's text rather than the card's edge so the two read as one block.</summary>
    private void ApplyLayout()
    {
        var stacked = AccessibilityDecoration.IsAccessibilityTextSize();

        _layout.ColumnDefinitions.Clear();
        _layout.RowDefinitions.Clear();
        _layout.ColumnDefinitions.Add(new ColumnDefinition(stacked ? GridLength.Star : GridLength.Auto));
        if (!stacked)
            _layout.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        _layout.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        if (stacked)
            _layout.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        Place(_labelGroup, 0, 0);
        Place(_value, stacked ? 1 : 0, stacked ? 0 : 1);

        _value.HorizontalTextAlignment = stacked ? TextAlignment.Start : TextAlignment.End;
        _value.Margin = stacked
            ? new Thickness(_icon.WidthRequest + _labelGroup.Spacing, 0, 0, 0)
            : Thickness.Zero;
    }

    private static void Place(View view, int row, int column)
    {
        view.SetValue(Grid.RowProperty, row);
        view.SetValue(Grid.ColumnProperty, column);
    }
}
