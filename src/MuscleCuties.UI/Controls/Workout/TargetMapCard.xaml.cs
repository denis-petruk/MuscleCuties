using MuscleCuties.UI.Models.UI.Cycle;

namespace MuscleCuties.UI.Controls.Workout;

/// <summary>B33 target card: stacks the bodies and their highlighted muscles when a target resolves, otherwise the text.</summary>
public partial class TargetMapCard : ContentView
{
    private const double SingleBodySize = 80;
    private const double PairedBodySize = 64;
    private const double FallbackSecondaryOpacity = 0.6;

    /// <summary>The bodies to draw, front before back; null or empty when the target has no map.</summary>
    public static readonly BindableProperty MapsProperty = BindableProperty.Create(
        nameof(Maps), typeof(IReadOnlyList<MuscleMapStack>), typeof(TargetMapCard), null,
        propertyChanged: static (bindable, _, _) => ((TargetMapCard)bindable).UpdateMaps());

    /// <summary>Spoken description of the drawn muscles, read by VoiceOver with the map.</summary>
    public static readonly BindableProperty MapDescriptionProperty = BindableProperty.Create(
        nameof(MapDescription), typeof(string), typeof(TargetMapCard), string.Empty,
        propertyChanged: static (bindable, _, value) =>
            SemanticProperties.SetDescription(((TargetMapCard)bindable).MapFrame, value as string ?? string.Empty));

    /// <summary>Primary targets text, or the unknown-targets explanation.</summary>
    public static readonly BindableProperty PrimaryTextProperty = BindableProperty.Create(
        nameof(PrimaryText), typeof(string), typeof(TargetMapCard), string.Empty,
        propertyChanged: static (bindable, _, value) => ((TargetMapCard)bindable).PrimaryLabel.Text = value as string ?? string.Empty);

    /// <summary>Secondary targets text, empty when there are none.</summary>
    public static readonly BindableProperty SecondaryTextProperty = BindableProperty.Create(
        nameof(SecondaryText), typeof(string), typeof(TargetMapCard), string.Empty,
        propertyChanged: static (bindable, _, value) =>
        {
            var card = (TargetMapCard)bindable;
            card.SecondaryLabel.Text = value as string ?? string.Empty;
            card.SecondaryLabel.IsVisible = !string.IsNullOrWhiteSpace(value as string);
        });

    /// <summary>Initializes the target card.</summary>
    public TargetMapCard()
    {
        InitializeComponent();
    }

    /// <summary>The bodies to draw beside the target text, front before back.</summary>
    public IReadOnlyList<MuscleMapStack>? Maps
    {
        get => (IReadOnlyList<MuscleMapStack>?)GetValue(MapsProperty);
        set => SetValue(MapsProperty, value);
    }

    /// <summary>Spoken description of the drawn muscles.</summary>
    public string MapDescription
    {
        get => (string)GetValue(MapDescriptionProperty);
        set => SetValue(MapDescriptionProperty, value);
    }

    /// <summary>Primary targets text.</summary>
    public string PrimaryText
    {
        get => (string)GetValue(PrimaryTextProperty);
        set => SetValue(PrimaryTextProperty, value);
    }

    /// <summary>Secondary targets text.</summary>
    public string SecondaryText
    {
        get => (string)GetValue(SecondaryTextProperty);
        set => SetValue(SecondaryTextProperty, value);
    }

    private void UpdateMaps()
    {
        var stacks = Maps ?? [];
        var hasMap = stacks.Count > 0;
        var size = stacks.Count > 1 ? PairedBodySize : SingleBodySize;
        var secondaryOpacity = Application.Current?.Resources.TryGetValue("UiOpacitySubtle", out var token) == true
            && token is double value
                ? value
                : FallbackSecondaryOpacity;

        BodiesLayout.Children.Clear();
        foreach (var stack in stacks)
        {
            var body = new Grid
            {
                WidthRequest = size,
                HeightRequest = size,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
                InputTransparent = true
            };
            body.Children.Add(new Image { Source = ImageSource.FromFile(stack.BaseFile), Aspect = Aspect.AspectFit });
            foreach (var overlay in stack.Overlays)
            {
                body.Children.Add(new Image
                {
                    Source = ImageSource.FromFile(overlay.OverlayFile),
                    Aspect = Aspect.AspectFit,
                    Opacity = overlay.IsPrimary ? 1 : secondaryOpacity
                });
            }
            BodiesLayout.Children.Add(body);
        }

        MapFrame.IsVisible = hasMap;
        TextStack.SetValue(Grid.ColumnProperty, hasMap ? 1 : 0);
        TextStack.SetValue(Grid.ColumnSpanProperty, hasMap ? 1 : 2);
    }
}
