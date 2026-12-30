namespace MuscleCuties.UI.Controls.Shared;

/// <summary>
/// A page's main action that shows its own progress: while busy only the label changes. The size and the brand colour
/// stay, so nothing on the page moves. Set <see cref="IdleText"/> and <see cref="BusyText"/> instead of Text.
/// </summary>
public sealed class ProgressButton : Button
{
    private const string NormalState = "Normal";

    public static readonly BindableProperty IdleTextProperty = BindableProperty.Create(
        nameof(IdleText), typeof(string), typeof(ProgressButton), string.Empty,
        propertyChanged: static (view, _, _) => ((ProgressButton)view).ShowLabel());

    public static readonly BindableProperty BusyTextProperty = BindableProperty.Create(
        nameof(BusyText), typeof(string), typeof(ProgressButton), string.Empty,
        propertyChanged: static (view, _, _) => ((ProgressButton)view).ShowLabel());

    public static readonly BindableProperty BusyAnnouncementProperty = BindableProperty.Create(
        nameof(BusyAnnouncement), typeof(string), typeof(ProgressButton));

    public static readonly BindableProperty IsBusyProperty = BindableProperty.Create(
        nameof(IsBusy), typeof(bool), typeof(ProgressButton), false,
        propertyChanged: static (view, _, _) => ((ProgressButton)view).OnBusyChanged());

    /// <summary>The label while nothing runs.</summary>
    public string? IdleText
    {
        get => (string?)GetValue(IdleTextProperty);
        set => SetValue(IdleTextProperty, value);
    }

    /// <summary>The label while the action runs.</summary>
    public string? BusyText
    {
        get => (string?)GetValue(BusyTextProperty);
        set => SetValue(BusyTextProperty, value);
    }

    /// <summary>What the screen reader says when the action starts; the busy label when it is not set.</summary>
    public string? BusyAnnouncement
    {
        get => (string?)GetValue(BusyAnnouncementProperty);
        set => SetValue(BusyAnnouncementProperty, value);
    }

    /// <summary>True while this button's own action runs.</summary>
    public bool IsBusy
    {
        get => (bool)GetValue(IsBusyProperty);
        set => SetValue(IsBusyProperty, value);
    }

    /// <summary>The page disables the button while it works; a busy button keeps the normal look, not the disabled one.</summary>
    protected override void ChangeVisualState()
    {
        if (IsBusy)
            VisualStateManager.GoToState(this, NormalState);
        else
            base.ChangeVisualState();
    }

    private void ShowLabel() => Text = IsBusy ? BusyText : IdleText;

    private void OnBusyChanged()
    {
        // The busy label may wrap differently, so the height is held until the action ends.
        if (IsBusy && Height > 0)
            HeightRequest = Height;
        else
            ClearValue(HeightRequestProperty);

        ShowLabel();
        ChangeVisualState();
        if (IsBusy && (BusyAnnouncement ?? BusyText) is { Length: > 0 } announcement)
            SemanticScreenReader.Default.Announce(announcement);
    }
}
