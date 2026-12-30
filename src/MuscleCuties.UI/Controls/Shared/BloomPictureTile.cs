using System.Windows.Input;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Shapes;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>The shared flat Bloom picture tile: a petal surface for a two-up row with a 17/600 title,
/// an optional accent chevron, support text and a small visual. Flat fill, no shadow.</summary>
public sealed class BloomPictureTile : Border
{
    public static readonly BindableProperty TitleProperty = BindableProperty.Create(
        nameof(Title), typeof(string), typeof(BloomPictureTile), null,
        propertyChanged: static (bindable, _, value) => ((BloomPictureTile)bindable)._title.Text = value as string ?? string.Empty);

    public static readonly BindableProperty DetailProperty = BindableProperty.Create(
        nameof(Detail), typeof(string), typeof(BloomPictureTile), null,
        propertyChanged: static (bindable, _, value) => ((BloomPictureTile)bindable).ApplyDetail(value as string));

    public static readonly BindableProperty ImageSourceProperty = BindableProperty.Create(
        nameof(ImageSource), typeof(ImageSource), typeof(BloomPictureTile), null,
        propertyChanged: static (bindable, _, value) => ((BloomPictureTile)bindable).ApplyImage((ImageSource?)value));

    public static readonly BindableProperty CommandProperty = BindableProperty.Create(
        nameof(Command), typeof(ICommand), typeof(BloomPictureTile), null);

    public static readonly BindableProperty CommandParameterProperty = BindableProperty.Create(
        nameof(CommandParameter), typeof(object), typeof(BloomPictureTile), null);

    private readonly Label _title;
    private readonly Label _detail;
    private readonly Image _image;

    public BloomPictureTile()
    {
        Padding = new Thickness(12);
        MinimumHeightRequest = 44;
        StrokeThickness = 0;
        StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(24) };
        SetDynamicResource(BackgroundColorProperty, "AdaptivePetal");

        var layout = new VerticalStackLayout { Spacing = 8 };
        var header = new Grid
        {
            ColumnSpacing = 4,
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            }
        };
        _title = BloomControlFactory.CreateLabel(null, "AppFontSemibold", "BloomFontSizeSupport", "AdaptiveInk");
        header.Add(_title);
        var chevron = new Microsoft.Maui.Controls.Shapes.Path();
        chevron.SetDynamicResource(StyleProperty, "RowChevron");
        header.Add(chevron);
        Grid.SetColumn((BindableObject)chevron, 1);
        layout.Add(header);

        _detail = BloomControlFactory.CreateLabel(null, "AppFontFamily", "BloomFontSizeCaption", "AdaptiveMuted");
        _detail.IsVisible = false;
        layout.Add(_detail);

        _image = new Image
        {
            HeightRequest = 56,
            Aspect = Aspect.AspectFit,
            HorizontalOptions = LayoutOptions.Start,
            IsVisible = false,
            InputTransparent = true
        };
        AutomationProperties.SetIsInAccessibleTree(_image, false);
        layout.Add(_image);

        Content = layout;

        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) =>
        {
            if (Command?.CanExecute(CommandParameter) == true)
                Command.Execute(CommandParameter);
        };
        GestureRecognizers.Add(tap);
    }

    /// <summary>The tile title.</summary>
    public string? Title
    {
        get => (string?)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>The optional support line.</summary>
    public string? Detail
    {
        get => (string?)GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    /// <summary>The optional visual at the bottom of the tile.</summary>
    public ImageSource? ImageSource
    {
        get => (ImageSource?)GetValue(ImageSourceProperty);
        set => SetValue(ImageSourceProperty, value);
    }

    /// <summary>The action run when the tile is tapped.</summary>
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

    private void ApplyDetail(string? detail)
    {
        _detail.Text = detail ?? string.Empty;
        _detail.IsVisible = !string.IsNullOrWhiteSpace(detail);
    }

    private void ApplyImage(ImageSource? source)
    {
        _image.Source = source;
        _image.IsVisible = source is not null;
    }
}
