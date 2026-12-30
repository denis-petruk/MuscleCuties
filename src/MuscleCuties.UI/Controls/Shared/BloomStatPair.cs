using Microsoft.Maui.Controls;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>The shared flat Bloom stat pair: a Literata number with its unit over a 13 pt caption.</summary>
public sealed class BloomStatPair : VerticalStackLayout
{
    public static readonly BindableProperty ValueProperty = BindableProperty.Create(
        nameof(Value), typeof(string), typeof(BloomStatPair), null,
        propertyChanged: static (bindable, _, value) => ((BloomStatPair)bindable)._value.Text = value as string ?? string.Empty);

    public static readonly BindableProperty UnitProperty = BindableProperty.Create(
        nameof(Unit), typeof(string), typeof(BloomStatPair), null,
        propertyChanged: static (bindable, _, value) => ((BloomStatPair)bindable).ApplyUnit(value as string));

    public static readonly BindableProperty CaptionProperty = BindableProperty.Create(
        nameof(Caption), typeof(string), typeof(BloomStatPair), null,
        propertyChanged: static (bindable, _, value) => ((BloomStatPair)bindable)._caption.Text = value as string ?? string.Empty);

    private readonly Label _value;
    private readonly Label _unit;
    private readonly Label _caption;

    public BloomStatPair()
    {
        Spacing = 2;
        HorizontalOptions = LayoutOptions.Center;

        var line = new HorizontalStackLayout { Spacing = 4, HorizontalOptions = LayoutOptions.Center };
        _value = BloomControlFactory.CreateLabel(null, "AppFontDisplay", "UiFontSize24", "AdaptiveInk");
        _value.LineBreakMode = LineBreakMode.NoWrap;
        _value.HorizontalTextAlignment = TextAlignment.Center;
        line.Add(_value);
        _unit = BloomControlFactory.CreateLabel(null, "AppFontFamily", "BloomFontSizeSupport", "AdaptiveMuted");
        _unit.LineBreakMode = LineBreakMode.NoWrap;
        _unit.VerticalOptions = LayoutOptions.End;
        line.Add(_unit);
        Children.Add(line);

        _caption = BloomControlFactory.CreateLabel(null, "AppFontFamily", "BloomFontSizeSupport", "AdaptiveMuted");
        _caption.HorizontalTextAlignment = TextAlignment.Center;
        Children.Add(_caption);
    }

    /// <summary>The number or status text.</summary>
    public string? Value
    {
        get => (string?)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>The optional unit next to the value.</summary>
    public string? Unit
    {
        get => (string?)GetValue(UnitProperty);
        set => SetValue(UnitProperty, value);
    }

    /// <summary>The caption under the value.</summary>
    public string? Caption
    {
        get => (string?)GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    private void ApplyUnit(string? unit)
    {
        _unit.Text = unit ?? string.Empty;
        _unit.IsVisible = !string.IsNullOrWhiteSpace(unit);
    }
}
