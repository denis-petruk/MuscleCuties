using MuscleCuties.Core.Services.Auth;
using MuscleCuties.UI.Controls.Profile;
using MuscleCuties.UI.ViewModels.Profile;

namespace MuscleCuties.UI.Pages.Profile;

/// <summary>
///     You tab: the profile summary and the settings rows.
/// </summary>
public partial class ProfilePage : ContentPage
{
    private readonly ProfileViewModel _viewModel;
    private IDisposable? _profileNameCapSubscription;
    private bool _hasPlayedEntry;
    private bool _isActionInProgress;

    /// <summary>Initializes the page and its view model.</summary>
    public ProfilePage(ProfileViewModel vm)
    {
        _viewModel = vm;
        this.InitializeAndBind(InitializeComponent, vm);
    }

    /// <summary>Starts the view model's work when the page appears.</summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (!_hasPlayedEntry)
        {
            _hasPlayedEntry = true;
            _ = PageEntryMotion.PlayAsync(PageRoot);
        }
        _profileNameCapSubscription ??= CappedTextSize.Attach(
            ProfileNameLabel, "UiFontSize18", "PresentationAccessibilityProfileNameMaxFontSize");
    }

    /// <summary>Pauses the view model when the page goes away.</summary>
    protected override void OnDisappearing()
    {
        _profileNameCapSubscription?.Dispose();
        _profileNameCapSubscription = null;
        base.OnDisappearing();
    }

    /// <summary>Translates a runtime string, for the confirmations built on this page rather than in the catalog.</summary>
    private static string T(string text)
    {
        return UiTextCatalog.TranslateRuntimeText(text);
    }

    /// <summary>Refreshes the profile when navigated to.</summary>
    protected override void OnNavigatedTo(NavigatedToEventArgs args)
    {
        base.OnNavigatedTo(args);
        // Refresh the Apple Health badge after returning from the connection page.
        _viewModel.Invalidate();
        var accountRevision = _viewModel.AccountRevision;
        this.BeginPageLoad(async () =>
        {
            await ProfileImagePicker.ProtectExistingAsync();
            if (accountRevision != _viewModel.AccountRevision)
                return;
            await _viewModel.LoadDataCommand.ExecuteAsync(null);
        });
    }

    /// <summary>Confirms, then signs out.</summary>
    private async void OnLogoutClicked(object? sender, EventArgs e)
    {
        if (_isActionInProgress)
            return;

        _isActionInProgress = true;
        try
        {
            var accountRevision = _viewModel.AccountRevision;
            var shouldLogout = await DisplayAlertAsync(
                T("Log out"),
                T("Are you sure you want to log out?"),
                T("Log out"),
                T("Cancel"));

            if (!shouldLogout || accountRevision != _viewModel.AccountRevision)
                return;

            await _viewModel.LogoutCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ProfilePage] OnLogoutClicked failed ({ex.GetType().Name}).");
        }
        finally
        {
            _isActionInProgress = false;
        }
    }

    /// <summary>Asks twice before deleting the account, then tells the view model to delete it with its data.</summary>
    private async void OnDeleteAccountClicked(object? sender, EventArgs e)
    {
        if (_isActionInProgress)
            return;

        _isActionInProgress = true;
        try
        {
            var accountRevision = _viewModel.AccountRevision;
            var confirmation = await _viewModel.CaptureDeletionConfirmationAsync();
            if (confirmation is null || accountRevision != _viewModel.AccountRevision)
                return;
            // First confirmation dialog
            var firstConfirm = await DisplayAlertAsync(
                UiTextCatalog.Get("Profile_Page_DeleteAccountAndLocalData"),
                T(
                    "Are you sure you want to delete your account? All workout logs, cycle records, nutrition logs, and progress photos stored in your account and on this device will be permanently deleted."),
                T("Continue"),
                T("Cancel"));

            if (!firstConfirm || accountRevision != _viewModel.AccountRevision ||
                confirmation.SessionVersion != AccountSessionGate.Shared.Version)
                return;

            // Second confirmation dialog
            var finalConfirm = await DisplayAlertAsync(
                T("Final Confirmation"),
                T(
                    "This action cannot be undone. It deletes this account's cloud and local records and photos. Other accounts on this device remain. You will see an error if cleanup is incomplete."),
                T("Delete this account"),
                T("Cancel"));

            if (!finalConfirm || accountRevision != _viewModel.AccountRevision ||
                confirmation.SessionVersion != AccountSessionGate.Shared.Version)
                return;

            await _viewModel.DeleteAccountAndDataCommand.ExecuteAsync(confirmation);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ProfilePage] OnDeleteAccountClicked failed ({ex.GetType().Name}).");
        }
        finally
        {
            _isActionInProgress = false;
        }
    }

    /// <summary>Offers a new photo or the app icon, then applies the choice.</summary>
    private async void OnProfileImageTapped(object? sender, EventArgs e)
    {
        if (_isActionInProgress)
            return;

        _isActionInProgress = true;
        try
        {
            var accountRevision = _viewModel.AccountRevision;
            var choosePhoto = T("Choose photo");
            var useIcon = T("Use MuscleCuties icon");
            var action = await DisplayActionSheetAsync(
                T("Profile image"),
                T("Cancel"),
                null,
                choosePhoto,
                useIcon);

            if (accountRevision != _viewModel.AccountRevision)
                return;

            switch (action)
            {
                case var photoSelection when photoSelection == choosePhoto:
                    await PickProfileImageAsync(_viewModel, accountRevision);
                    break;
                case var iconSelection when iconSelection == useIcon:
                    await _viewModel.UpdateProfileImageAsync(null);
                    break;
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ProfilePage] OnProfileImageTapped failed ({ex.GetType().Name}).");
            await DisplayAlertAsync(
                T("Profile image"),
                T("Could not save the profile photo. Please try again."),
                UiTextCatalog.Get("Profile_Privacy_Ok"));
        }
        finally
        {
            _isActionInProgress = false;
        }
    }

    /// <summary>Picks and stores a new avatar, reporting a failure on the page.</summary>
    private async Task PickProfileImageAsync(ProfileViewModel viewModel, int accountRevision)
    {
        try
        {
            var rawPath = await ProfileImagePicker.PickAndStoreAsync();
            if (string.IsNullOrWhiteSpace(rawPath))
                return;

            if (accountRevision != viewModel.AccountRevision)
            {
                DeleteTemporaryImage(rawPath);
                return;
            }

            await CropModalLazy.LoadIfNeededAsync(true);
            if (accountRevision != viewModel.AccountRevision)
            {
                DeleteTemporaryImage(rawPath);
                return;
            }
            var cropModal = (ProfileImageCropModal)CropModalLazy.Content;
            CropModalLazy.InputTransparent = false;
            try
            {
                var croppedPath = await cropModal.ShowAsync(rawPath);
                if (!string.IsNullOrWhiteSpace(croppedPath))
                {
                    if (accountRevision != viewModel.AccountRevision)
                    {
                        DeleteTemporaryImage(croppedPath);
                        return;
                    }
                    try
                    {
                        await viewModel.UpdateProfileImageAsync(croppedPath);
                    }
                    finally
                    {
                        DeleteTemporaryImage(croppedPath);
                    }
                }
            }
            finally
            {
                CropModalLazy.InputTransparent = true;
                DeleteTemporaryImage(rawPath);
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ProfilePage] Profile image update failed: {ex}");
            if (accountRevision != viewModel.AccountRevision)
                return;
            await DisplayAlertAsync(
                T("Profile image"),
                T("Could not save the profile photo. Please try again."),
                UiTextCatalog.Get("Profile_Privacy_Ok"));
        }
    }

    /// <summary>Deletes a temporary cropping file without turning a successful save into an error.</summary>
    private static void DeleteTemporaryImage(string path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine($"[ProfilePage] Temporary image could not be deleted: {ex.Message}");
        }
    }
}
