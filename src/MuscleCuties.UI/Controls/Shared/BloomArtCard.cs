using System.Windows.Input;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Shapes;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>The shared flat Bloom art card: a petal surface with a 13/600 accent label, a 19/600
/// title, 13 pt support text and companion or map art 96-124 pt tall. Flat fill, no shadow.</summary>
public sealed class BloomArtCard : Border
{
    public static readonly BindableProperty LabelTextProperty = BindableProperty.Create(
        nameof(LabelText), typeof(string), typeof(BloomArtCard), null,
        propertyChanged: static (bindable, _, value) => ((BloomArtCard)bindable)._label.Text = value as string ?? string.Empty);

    public static readonly BindableProperty TitleProperty = BindableProperty.Create(
        nameof(Title), typeof(string), typeof(BloomArtCard), null,
        propertyChanged: static (bindable, _, value) => ((BloomArtCard)bindable)._title.Text = value as string ?? string.Empty);

    public static readonly BindableProperty SupportProperty = BindableProperty.Create(
        nameof(Support), typeof(string), typeof(BloomArtCard), null,
        propertyChanged: static (bindable, _, value) => ((BloomArtCard)bindable).ApplySupport(value as string));

    public static readonly BindableProperty ImageSourceProperty = BindableProperty.Create(
        nameof(ImageSource), typeof(ImageSource), typeof(BloomArtCard), null,
        propertyChanged: static (bindable, _, value) => ((BloomArtCard)bindable).ApplyImage((ImageSource?)value));

    public static readonly BindableProperty CommandProperty = BindableProperty.Create(
        nameof(Command), typeof(ICommand), typeof(BloomArtCard), null);

    public static readonly BindableProperty CommandParameterProperty = BindableProperty.Create(
        nameof(CommandParameter), typeof(object), typeof(BloomArtCard), null);

    private readonly Label _label;
    private readonly Label _title;
    private readonly Label _support;
    private readonly Image _image;

    public BloomArtCard()
    {
        Padding = new Thickness(16);
        StrokeThickness = 0;
        StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(24) };
        SetDynamicResource(BackgroundColorProperty, "AdaptivePetal");

        var layout = new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            }
        };

        var texts = new VerticalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center };
        _label = BloomControlFactory.CreateLabel(null, "AppFontSemibold", "BloomFontSizeSupport", "AdaptiveAccent");
        _title = BloomControlFactory.CreateLabel(null, "AppFontSemibold", "BloomFontSizeSection", "AdaptiveInk");
        _support = BloomControlFactory.CreateLabel(null, "AppFontFamily", "BloomFontSizeSupport", "AdaptiveMuted");
        _support.IsVisible = false;
        texts.Add(_label);
        texts.Add(_title);
        texts.Add(_support);
        layout.Add(texts);

        _image = new Image
        {
            WidthRequest = 112,
            HeightRequest = 112,
            Aspect = Aspect.AspectFit,
            IsVisible = false,
            InputTransparent = true
        };
        AutomationProperties.SetIsInAccessibleTree(_image, false);
        layout.Add(_image);
        Grid.SetColumn((BindableObject)_image, 1);

        Content = layout;

        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) =>
        {
            if (Command?.CanExecute(CommandParameter) == true)
                Command.Execute(CommandParameter);
        };
        GestureRecognizers.Add(tap);
    }

    /// <summary>The accent label above the title.</summary>
    public string? LabelText
    {
        get => (string?)GetValue(LabelTextProperty);
        set => SetValue(LabelTextProperty, value);
    }

    /// <summary>The card title.</summary>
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

    /// <summary>The kitten or map art, 96-124 pt.</summary>
    public ImageSource? ImageSource
    {
        get => (ImageSource?)GetValue(ImageSourceProperty);
        set => SetValue(ImageSourceProperty, value);
    }

    /// <summary>The action run when the card is tapped.</summary>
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

    private void ApplySupport(string? support)
    {
        _support.Text = support ?? string.Empty;
        _support.IsVisible = !string.IsNullOrWhiteSpace(support);
    }

    private void ApplyImage(ImageSource? source)
    {
        _image.Source = source;
        _image.IsVisible = source is not null;
    }
}
