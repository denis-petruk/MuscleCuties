using System.Windows.Input;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Shapes;
using MuscleCuties.UI.Resources.Styles;
using MuscleCuties.UI.Services.Localization;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>The shared five-tab bar: Today, Cycle, Train, Nutrition, You. The selected tab is an
/// accent pill; the others sit on the canvas with ink icon and label.</summary>
public sealed class BloomTabBar : Grid
{
    public static readonly BindableProperty SelectedIndexProperty = BindableProperty.Create(
        nameof(SelectedIndex), typeof(int), typeof(BloomTabBar), 0,
        propertyChanged: static (bindable, _, value) => ((BloomTabBar)bindable).ApplySelection((int)value));

    public static readonly BindableProperty TabSelectedCommandProperty = BindableProperty.Create(
        nameof(TabSelectedCommand), typeof(ICommand), typeof(BloomTabBar), null);

    private static readonly (string Icon, string LabelKey)[] Tabs =
    {
        ("tab_today", "Tab_Today"),
        ("tab_cycle", "Tab_Cycle"),
        ("tab_train", "Tab_Train"),
        ("tab_nutrition", "Tab_Nutrition"),
        ("tab_you", "Tab_You")
    };

    private readonly Border[] _cells = new Border[5];
    private readonly Image[] _icons = new Image[5];
    private readonly Label[] _labels = new Label[5];
    private bool _themeSubscribed;

    public BloomTabBar()
    {
        ColumnSpacing = 4;
        for (var column = 0; column < 5; column++)
            ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));

        for (var index = 0; index < 5; index++)
        {
            var cell = new Border
            {
                Padding = new Thickness(4, 8),
                MinimumHeightRequest = 56,
                StrokeThickness = 0,
                StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(18) }
            };
            _cells[index] = cell;
            Children.Add(cell);
            Grid.SetColumn((BindableObject)cell, index);

            var content = new VerticalStackLayout { Spacing = 2, HorizontalOptions = LayoutOptions.Center };
            var icon = new Image { WidthRequest = 22, HeightRequest = 22, Aspect = Aspect.AspectFit, InputTransparent = true };
            AutomationProperties.SetIsInAccessibleTree(icon, false);
            _icons[index] = icon;
            content.Add(icon);

            var label = BloomControlFactory.CreateLabel(UiTextCatalog.Get(Tabs[index].LabelKey),
                "AppFontSemibold", "BloomFontSizeCaption", "AdaptiveMuted");
            label.HorizontalTextAlignment = TextAlignment.Center;
            _labels[index] = label;
            content.Add(label);
            cell.Content = content;

            var tabIndex = index;
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) =>
            {
                SelectedIndex = tabIndex;
                if (TabSelectedCommand?.CanExecute(tabIndex) == true)
                    TabSelectedCommand.Execute(tabIndex);
            };
            cell.GestureRecognizers.Add(tap);
        }

        ApplySelection(0);
    }

    /// <summary>The zero-based selected tab index.</summary>
    public int SelectedIndex
    {
        get => (int)GetValue(SelectedIndexProperty);
        set => SetValue(SelectedIndexProperty, value);
    }

    /// <summary>The command run with the tab index when a tab is tapped.</summary>
    public ICommand? TabSelectedCommand
    {
        get => (ICommand?)GetValue(TabSelectedCommandProperty);
        set => SetValue(TabSelectedCommandProperty, value);
    }

    /// <summary>Subscribes to theme changes so the tab artwork follows Day and Dusk.</summary>
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        if (Handler is not null && !_themeSubscribed)
        {
            AppThemeResources.AdaptiveThemeChanged += OnThemeChanged;
            _themeSubscribed = true;
        }
        else if (Handler is null && _themeSubscribed)
        {
            AppThemeResources.AdaptiveThemeChanged -= OnThemeChanged;
            _themeSubscribed = false;
        }

        ApplySelection(SelectedIndex);
    }

    /// <summary>Drops the theme handler when the bar is torn down.</summary>
    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        if (args.NewHandler is null && _themeSubscribed)
        {
            AppThemeResources.AdaptiveThemeChanged -= OnThemeChanged;
            _themeSubscribed = false;
        }

        base.OnHandlerChanging(args);
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        if (MainThread.IsMainThread)
            ApplySelection(SelectedIndex);
        else
            MainThread.BeginInvokeOnMainThread(() => ApplySelection(SelectedIndex));
    }

    private void ApplySelection(int selectedIndex)
    {
        var current = Math.Clamp(selectedIndex, 0, 4);
        var suffix = AppThemeResources.IsDark ? "_dark" : string.Empty;
        for (var index = 0; index < 5; index++)
        {
            var selected = index == current;
            _cells[index].SetDynamicResource(VisualElement.BackgroundColorProperty,
                selected ? "AdaptiveAccent" : "Transparent");
            _labels[index].SetDynamicResource(Label.TextColorProperty,
                selected ? "AdaptiveOnAccent" : "AdaptiveInk");
            _icons[index].Source = ImageSource.FromFile($"{Tabs[index].Icon}{suffix}.png");
        }
    }
}
