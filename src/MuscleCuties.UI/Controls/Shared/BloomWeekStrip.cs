using System.Collections;
using System.Windows.Input;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Shapes;
using MuscleCuties.UI.Models.UI.Dashboard;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>The shared flat Bloom week strip: seven days, selected = filled accent plus dot,
/// occupied differs from selected by a dot only. Today is the only screen that shows it.</summary>
public sealed class BloomWeekStrip : Grid
{
    public static readonly BindableProperty DaysProperty = BindableProperty.Create(
        nameof(Days), typeof(IEnumerable), typeof(BloomWeekStrip), null,
        propertyChanged: static (bindable, _, value) => ((BloomWeekStrip)bindable).Rebuild(value as IEnumerable));

    public static readonly BindableProperty DaySelectedCommandProperty = BindableProperty.Create(
        nameof(DaySelectedCommand), typeof(ICommand), typeof(BloomWeekStrip), null);

    private readonly List<Grid> _cells = new();

    public BloomWeekStrip()
    {
        ColumnSpacing = 4;
        for (var column = 0; column < 7; column++)
            ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
    }

    /// <summary>The seven days, or fewer when the strip is being built.</summary>
    public IEnumerable? Days
    {
        get => (IEnumerable?)GetValue(DaysProperty);
        set => SetValue(DaysProperty, value);
    }

    /// <summary>The command run with the day index when a cell is tapped.</summary>
    public ICommand? DaySelectedCommand
    {
        get => (ICommand?)GetValue(DaySelectedCommandProperty);
        set => SetValue(DaySelectedCommandProperty, value);
    }

    private void Rebuild(IEnumerable? source)
    {
        Children.Clear();
        _cells.Clear();
        var days = source?.Cast<object?>().OfType<BloomWeekDay>().Take(7).ToArray() ?? Array.Empty<BloomWeekDay>();
        for (var index = 0; index < 7; index++)
        {
            var day = index < days.Length ? days[index] : null;
            var cell = BuildCell(day, index);
            Children.Add(cell);
            Grid.SetColumn((BindableObject)cell, index);
            _cells.Add(cell);
        }
    }

    private Grid BuildCell(BloomWeekDay? day, int index)
    {
        var selected = day?.IsSelected == true;
        var cell = new Grid
        {
            MinimumWidthRequest = 44,
            MinimumHeightRequest = 64,
            RowSpacing = 2,
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto)
            }
        };
        var pill = new Border
        {
            Padding = new Thickness(4, 6),
            MinimumHeightRequest = 64,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(18) }
        };
        pill.SetDynamicResource(VisualElement.BackgroundColorProperty, selected ? "AdaptiveAccent" : "Transparent");

        var content = new VerticalStackLayout { Spacing = 2, HorizontalOptions = LayoutOptions.Center };
        var dayName = BloomControlFactory.CreateLabel(day?.DayLabel, "AppFontFamily", "BloomFontSizeCaption",
            selected ? "AdaptiveOnAccent" : "AdaptiveMuted");
        dayName.HorizontalTextAlignment = TextAlignment.Center;
        content.Add(dayName);

        var dayNumber = BloomControlFactory.CreateLabel(day?.DayNumber, "AppFontSemibold", "UiFontSize17",
            selected ? "AdaptiveOnAccent" : "AdaptiveInk");
        dayNumber.HorizontalTextAlignment = TextAlignment.Center;
        content.Add(dayNumber);

        var dot = new Ellipse
        {
            WidthRequest = 4,
            HeightRequest = 4,
            HorizontalOptions = LayoutOptions.Center,
            IsVisible = day is not null && (selected || day.IsOccupied)
        };
        dot.SetDynamicResource(Shape.FillProperty, selected ? "AdaptiveOnAccent" : "AdaptiveAccent");
        content.Add(dot);
        pill.Content = content;
        cell.Add(pill);

        if (day is not null)
        {
            SemanticProperties.SetDescription(pill, day.AccessibilityText);
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) =>
            {
                if (DaySelectedCommand?.CanExecute(index) == true)
                    DaySelectedCommand.Execute(index);
            };
            pill.GestureRecognizers.Add(tap);
        }

        return cell;
    }
}
