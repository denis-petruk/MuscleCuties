using System.ComponentModel;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>A native action scoped to its own password field, including its spoken name.</summary>
public sealed class PasswordRevealButton : Button
{
    public static readonly BindableProperty FieldProperty = BindableProperty.Create(
        nameof(Field), typeof(Entry), typeof(PasswordRevealButton),
        propertyChanged: static (view, before, after) => ((PasswordRevealButton)view).Attach((Entry?)before, (Entry?)after));

    public Entry? Field
    {
        get => (Entry?)GetValue(FieldProperty);
        set => SetValue(FieldProperty, value);
    }

    public bool IsConfirmation { get; set; }

    public PasswordRevealButton()
    {
        Clicked += (_, _) =>
        {
            if (IsEnabled && Field is { IsEnabled: true } field)
                field.IsPassword = !field.IsPassword;
        };
        Loaded += (_, _) => RefreshLabel();
    }

    private void Attach(Entry? before, Entry? after)
    {
        if (before is not null) before.PropertyChanged -= OnFieldChanged;
        if (after is not null) after.PropertyChanged += OnFieldChanged;
        RefreshLabel();
    }

    private void OnFieldChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Entry.IsPassword)) RefreshLabel();
    }

    private void RefreshLabel()
    {
        var masked = Field?.IsPassword != false;
        Text = UiTextCatalog.Get(masked ? "Auth_ShowPassword" : "Auth_HidePassword");
        SemanticProperties.SetDescription(this, UiTextCatalog.Get((IsConfirmation, masked) switch
        {
            (true, true) => "Auth_ShowConfirmationAction",
            (true, false) => "Auth_HideConfirmationAction",
            (false, true) => "Auth_ShowPasswordAction",
            _ => "Auth_HidePasswordAction"
        }));
    }
}
