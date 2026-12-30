using System.Windows.Input;
using MuscleCuties.UI.Models.UI.Common;

namespace MuscleCuties.UI.Controls.Nutrition;

/// <summary>One logged meal as a tappable row, in the same shape as the rows of the menu.</summary>
public partial class MealCardView : ContentView
{
    /// <summary>Initializes the row declared in its XAML.</summary>
    public MealCardView()
    {
        InitializeComponent();
    }

    public static readonly BindableProperty HeadingProperty = BindableProperty.Create(
        nameof(Heading), typeof(string), typeof(MealCardView), string.Empty,
        propertyChanged: (bindable, _, _) =>
            ((MealCardView)bindable).OnPropertyChanged(nameof(HasHeading)));

    public static readonly BindableProperty MealNameProperty = BindableProperty.Create(
        nameof(MealName), typeof(string), typeof(MealCardView), string.Empty);

    public static readonly BindableProperty DetailTextProperty = BindableProperty.Create(
        nameof(DetailText), typeof(string), typeof(MealCardView), string.Empty);

    public static readonly BindableProperty MealTypeIconDataProperty = BindableProperty.Create(
        nameof(MealTypeIconData), typeof(string), typeof(MealCardView), string.Empty);

    public static readonly BindableProperty PictureProperty = BindableProperty.Create(
        nameof(Picture), typeof(TileArt), typeof(MealCardView), null,
        propertyChanged: (bindable, _, _) =>
            ((MealCardView)bindable).OnPropertyChanged(nameof(ShowsMealTypeIcon)));

    public static readonly BindableProperty SemanticDescriptionProperty = BindableProperty.Create(
        nameof(SemanticDescription), typeof(string), typeof(MealCardView), string.Empty);

    public static readonly BindableProperty OpenCommandProperty = BindableProperty.Create(
        nameof(OpenCommand), typeof(ICommand), typeof(MealCardView));

    public static readonly BindableProperty OpenCommandParameterProperty = BindableProperty.Create(
        nameof(OpenCommandParameter), typeof(object), typeof(MealCardView));

    /// <summary>The meal, small above the dish; empty when the row above already says it.</summary>
    public string Heading
    {
        get => (string)GetValue(HeadingProperty);
        set => SetValue(HeadingProperty, value);
    }

    /// <summary>The dish or food.</summary>
    public string MealName
    {
        get => (string)GetValue(MealNameProperty);
        set => SetValue(MealNameProperty, value);
    }

    /// <summary>Calories and protein, with their units.</summary>
    public string DetailText
    {
        get => (string)GetValue(DetailTextProperty);
        set => SetValue(DetailTextProperty, value);
    }

    /// <summary>Outline of the meal, for a row without a picture.</summary>
    public string MealTypeIconData
    {
        get => (string)GetValue(MealTypeIconDataProperty);
        set => SetValue(MealTypeIconDataProperty, value);
    }

    /// <summary>The picture of the dish or food; null keeps the outline.</summary>
    public TileArt? Picture
    {
        get => (TileArt?)GetValue(PictureProperty);
        set => SetValue(PictureProperty, value);
    }

    /// <summary>What a screen reader says for the row.</summary>
    public string SemanticDescription
    {
        get => (string)GetValue(SemanticDescriptionProperty);
        set => SetValue(SemanticDescriptionProperty, value);
    }

    /// <summary>Opens the meal.</summary>
    public ICommand? OpenCommand
    {
        get => (ICommand?)GetValue(OpenCommandProperty);
        set => SetValue(OpenCommandProperty, value);
    }

    /// <summary>The meal that the row stands for.</summary>
    public object? OpenCommandParameter
    {
        get => GetValue(OpenCommandParameterProperty);
        set => SetValue(OpenCommandParameterProperty, value);
    }

    /// <summary>True when the row names its meal.</summary>
    public bool HasHeading => !string.IsNullOrWhiteSpace(Heading);

    /// <summary>True while no picture is known, so the outline shows instead.</summary>
    public bool ShowsMealTypeIcon => Picture is null;
}
