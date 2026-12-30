using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Shapes;
using MuscleCuties.UI.Services.Localization;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>The shared sign-up progress bar: one segment and label each for Account, Verify and
/// Profile. The current step is accent, completed steps stay accent, upcoming steps stay hairline.</summary>
public sealed class BloomSignupProgress : Grid
{
    public static readonly BindableProperty StepProperty = BindableProperty.Create(
        nameof(Step), typeof(int), typeof(BloomSignupProgress), 0,
        propertyChanged: static (bindable, _, value) => ((BloomSignupProgress)bindable).ApplyStep((int)value));

    private static readonly string[] LabelKeys =
    {
        "Bloom_SignupStep_Account",
        "Bloom_SignupStep_Verify",
        "Bloom_SignupStep_Profile"
    };

    private readonly Border[] _segments = new Border[3];
    private readonly Label[] _labels = new Label[3];

    public BloomSignupProgress()
    {
        ColumnSpacing = 8;
        RowSpacing = 6;
        AutomationId = "BloomSignupProgress";
        SemanticProperties.SetDescription(this, UiTextCatalog.Get("Bloom_SignupProgress_Description"));
        for (var column = 0; column < 3; column++)
            ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        for (var index = 0; index < 3; index++)
        {
            var segment = new Border
            {
                HeightRequest = 3,
                StrokeThickness = 0,
                StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(2) }
            };
            _segments[index] = segment;
            Children.Add(segment);
            Grid.SetColumn((BindableObject)segment, index);

            var label = BloomControlFactory.CreateLabel(UiTextCatalog.Get(LabelKeys[index]),
                "AppFontSemibold", "BloomFontSizeSupport", "AdaptiveMuted");
            _labels[index] = label;
            Children.Add(label);
            Grid.SetColumn((BindableObject)label, index);
            Grid.SetRow((BindableObject)label, 1);
        }

        ApplyStep(0);
    }

    /// <summary>The zero-based current step: 0 Account, 1 Verify, 2 Profile.</summary>
    public int Step
    {
        get => (int)GetValue(StepProperty);
        set => SetValue(StepProperty, value);
    }

    private void ApplyStep(int step)
    {
        var current = Math.Clamp(step, 0, 2);
        for (var index = 0; index < 3; index++)
        {
            var reached = index <= current;
            var active = index == current;
            _segments[index].SetDynamicResource(VisualElement.BackgroundColorProperty,
                reached ? "AdaptiveAccent" : "AdaptiveHairline");
            _labels[index].SetDynamicResource(Label.TextColorProperty,
                active ? "AdaptiveAccent" : "AdaptiveMuted");
        }
    }
}
