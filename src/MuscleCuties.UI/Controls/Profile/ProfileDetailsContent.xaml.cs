using MuscleCuties.UI.ViewModels.Profile;

namespace MuscleCuties.UI.Controls.Profile;

/// <summary>
///     Profile settings rows; each row opens the page named by its command parameter.
/// </summary>
public partial class ProfileDetailsContent : ContentView
{
    /// <summary>Initializes the content declared in its XAML.</summary>
    public ProfileDetailsContent()
    {
        InitializeComponent();
    }

    /// <summary>Opens the vault from either card target.</summary>
    private void OnOpenVaultClicked(object? sender, EventArgs e)
    {
        if (BindingContext is ProfileViewModel viewModel)
            viewModel.OpenVaultCommand.Execute(null);
    }
}
