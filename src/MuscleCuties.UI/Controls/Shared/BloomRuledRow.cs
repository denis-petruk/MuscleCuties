using System.Windows.Input;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Shapes;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>The shared flat Bloom ruled list row: an icon well, a 17/600 title, 13 pt support text, an
/// optional chevron and one hairline beneath. Every row is at least 44 pt tall.</summary>
public sealed class BloomRuledRow : Grid
{
    public static readonly BindableProperty IconDataProperty = BindableProperty.Create(
        nameof(IconData), typeof(string), typeof(BloomRuledRow), null,
        propertyChanged: static (bindable, _, value) => ((BloomRuledRow)bindable).ApplyIcon(value as string));

    public static readonly BindableProperty TitleProperty = BindableProperty.Create(
        nameof(Title), typeof(string), typeof(BloomRuledRow), null,
        propertyChanged: static (bindable, _, value) => {
            var row = (BloomRuledRow)bindable;
            row._title.Text = value as string ?? string.Empty;
            row.ApplyAccessibility();
        });

    public static readonly BindableProperty SupportProperty = BindableProperty.Create(
        nameof(Support), typeof(string), typeof(BloomRuledRow), null,
        propertyChanged: static (bindable, _, value) => ((BloomRuledRow)bindable).ApplySupport(value as string));

    public static readonly BindableProperty ShowChevronProperty = BindableProperty.Create(
        nameof(ShowChevron), typeof(bool), typeof(BloomRuledRow), true,
        propertyChanged: static (bindable, _, value) => ((BloomRuledRow)bindable)._chevron.IsVisible = (bool)value);

    public static readonly BindableProperty CommandProperty = BindableProperty.Create(
        nameof(Command), typeof(ICommand), typeof(BloomRuledRow), null,
        propertyChanged: static (bindable, _, _) => ((BloomRuledRow)bindable).ApplyAccessibility());

    public static readonly BindableProperty CommandParameterProperty = BindableProperty.Create(
        nameof(CommandParameter), typeof(object), typeof(BloomRuledRow), null);

    private readonly Border _iconWell;
    private readonly Microsoft.Maui.Controls.Shapes.Path _icon;
    private readonly Label _title;
    private readonly Label _support;
    private readonly Microsoft.Maui.Controls.Shapes.Path _chevron;

    public BloomRuledRow()
    {
        Padding = new Thickness(0, 12);
        ColumnSpacing = 12;
        MinimumHeightRequest = 44;

        ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        _iconWell = new Border
        {
            WidthRequest = 44,
            HeightRequest = 44,
            Padding = 10,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(22) },
            VerticalOptions = LayoutOptions.Center
        };
        _iconWell.SetDynamicResource(VisualElement.BackgroundColorProperty, "AdaptivePetal");
        _icon = new Microsoft.Maui.Controls.Shapes.Path
        {
            Aspect = Stretch.Uniform,
            StrokeThickness = 1.8,
            StrokeLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            InputTransparent = true
        };
        _icon.SetDynamicResource(Shape.StrokeProperty, "AdaptiveAccentBrush");
        AutomationProperties.SetIsInAccessibleTree(_icon, false);
        _iconWell.Content = _icon;
        Children.Add(_iconWell);

        var texts = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
        _title = BloomControlFactory.CreateLabel(null, "AppFontSemibold", "BloomFontSizeBody", "AdaptiveInk");
        _support = BloomControlFactory.CreateLabel(null, "AppFontFamily", "BloomFontSizeSupport", "AdaptiveMuted");
        _support.IsVisible = false;
        texts.Add(_title);
        texts.Add(_support);
        Children.Add(texts);
        Grid.SetColumn((BindableObject)texts, 1);

        _chevron = new Microsoft.Maui.Controls.Shapes.Path();
        _chevron.SetDynamicResource(StyleProperty, "RowChevron");
        Children.Add(_chevron);
        Grid.SetColumn((BindableObject)_chevron, 2);

        var rule = new BoxView { HeightRequest = 1, Margin = new Thickness(0, 10, 0, 0) };
        rule.SetDynamicResource(BoxView.ColorProperty, "AdaptiveHairline");
        Children.Add(rule);
        Grid.SetRow((BindableObject)rule, 1);
        Grid.SetColumnSpan((BindableObject)rule, 3);

        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => Execute();
        GestureRecognizers.Add(tap);
    }

    /// <summary>Optional leading icon as outline path data, drawn in the accent colour so it reads on Day and Dusk.
    /// The petal well is hidden when no icon is supplied.</summary>
    public string? IconData
    {
        get => (string?)GetValue(IconDataProperty);
        set => SetValue(IconDataProperty, value);
    }

    /// <summary>The row title.</summary>
    public string? Title
    {
        get => (string?)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>The support line under the title.</summary>
    public string? Support
    {
        get => (string?)GetValue(SupportProperty);
        set => SetValue(SupportProperty, value);
    }

    /// <summary>Whether the trailing chevron shows.</summary>
    public bool ShowChevron
    {
        get => (bool)GetValue(ShowChevronProperty);
        set => SetValue(ShowChevronProperty, value);
    }

    /// <summary>The action run when the row is tapped.</summary>
    public ICommand? Command
    {
        get => (ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    /// <summary>The parameter passed to <see cref="Command"/>.</summary>
    public object? CommandParameter
    {
        get => GetValue(CommandParameterProperty);
        set => SetValue(CommandParameterProperty, value);
    }

    private void ApplyIcon(string? data)
    {
        _icon.Data = string.IsNullOrWhiteSpace(data)
            ? null
            : (Geometry?)new PathGeometryConverter().ConvertFromInvariantString(data);
        _iconWell.IsVisible = _icon.Data is not null;
    }

    private void ApplySupport(string? support)
    {
        _support.Text = support ?? string.Empty;
        _support.IsVisible = !string.IsNullOrWhiteSpace(support);
        ApplyAccessibility();
    }

    /// <summary>A row with an action is one named button; a plain row is read label by label.</summary>
    private void ApplyAccessibility()
    {
        if (Command is null)
            return;

        SemanticProperties.SetDescription(this, _support.IsVisible ? $"{Title}. {Support}" : Title);
        AccessibleButton.SetIsButton(this, true);
    }

    private void Execute()
    {
        if (Command?.CanExecute(CommandParameter) == true)
            Command.Execute(CommandParameter);
    }
}
