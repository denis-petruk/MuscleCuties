using MuscleCuties.UI.Controls.Shared;
using MuscleCuties.UI.Models.UI.Common;
using MuscleCuties.UI.ViewModels.Profile;

namespace MuscleCuties.UI.Pages.Profile;

/// <summary>
///     Personal details: name, birth date, and body measurements.
/// </summary>
public partial class ProfilePersonalInfoPage : ContentPage
{
    /// <summary>Initializes the page and its view model.</summary>
    public ProfilePersonalInfoPage(ProfilePersonalInfoViewModel vm)
    {
        this.InitializeAndBind(InitializeComponent, vm);
    }

    /// <summary>Loads the profile when navigated to.</summary>
    protected override void OnNavigatedTo(NavigatedToEventArgs args)
    {
        base.OnNavigatedTo(args);
        this.BeginPageLoad(() =>
            ((ProfilePersonalInfoViewModel)BindingContext).LoadDataCommand.ExecuteAsync(null));
    }

    /// <summary>Releases the page when navigated away from.</summary>
    protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
    {
        var vm = (ProfilePersonalInfoViewModel)BindingContext;
        vm.ResetMeasurementVisit();
        vm.MaskSensitiveInputs();
        base.OnNavigatedFrom(args);
    }

    /// <summary>Closes the open sheet before leaving the page.</summary>
    protected override bool OnBackButtonPressed()
    {
        if (BindingContext is ProfilePersonalInfoViewModel vm && vm.HasUnsavedChanges)
        {
            vm.BackCommand.Execute(null);
            return true;
        }

        return base.OnBackButtonPressed();
    }

    /// <summary>Opens the editor for the measurement row that was tapped and scrolls it into view.</summary>
    private async void OnEditMeasurementClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: MeasurementHistoryRow reading } ||
            BindingContext is not ProfilePersonalInfoViewModel viewModel ||
            !viewModel.BeginEditMeasurement(reading))
            return;

        await ScrollToOpenedAsync(MeasurementEditor);
    }

    /// <summary>Brings the password fields into view once the link has opened them.</summary>
    private async void OnChangePasswordLinkClicked(object? sender, EventArgs e) =>
        await ScrollToOpenedAsync(PasswordSection);

    /// <summary>Brings the measurements into view once the link has opened them.</summary>
    private async void OnMeasurementsLinkClicked(object? sender, EventArgs e) =>
        await ScrollToOpenedAsync(MeasurementSection);

    /// <summary>Scrolls to a part that was just opened, once it has its place on the page; before that it still
    /// reports the top, and the page would jump there.</summary>
    private async Task ScrollToOpenedAsync(VisualElement part)
    {
        try
        {
            for (var wait = 0; wait < 20 && (part.Height <= 0 || part.Y <= 0); wait++) await Task.Delay(16);
            await PersonalInfoScroll.ScrollToAsync((Element)part, ScrollToPosition.Start, true);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ProfilePersonalInfoPage] ScrollToAsync failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Reports the new birth date so the age rule is re-applied.</summary>
    private void OnPersonalInfoBirthDateSelected(object? sender, ThemedDateChangedEventArgs e)
    {
        ((ProfilePersonalInfoViewModel)BindingContext).MarkBirthDateSelected();
    }
}
