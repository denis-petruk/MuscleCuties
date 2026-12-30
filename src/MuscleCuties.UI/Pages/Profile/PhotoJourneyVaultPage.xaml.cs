using MuscleCuties.UI.ViewModels.Profile;

namespace MuscleCuties.UI.Pages.Profile;

/// <summary>
///     Photo journey vault: progress photos, side-by-side comparison, and visibility controls.
/// </summary>
public partial class PhotoJourneyVaultPage : ContentPage
{
    public const int PhotoUnavailableOverlayRow = 2;
    public const int ComparisonSelectionRow = 3;
    public const int ComparisonSecondColumnIndex = 1;
    public const int ComparisonOverlayPageRow = 1;
    private readonly PhotoJourneyVaultViewModel _viewModel;
    private bool _isAddingPhoto;

    /// <summary>Initializes the page and its view model.</summary>
    public PhotoJourneyVaultPage(PhotoJourneyVaultViewModel vm)
    {
        _viewModel = this.InitializeAndBind(InitializeComponent, vm);
    }

    /// <summary>Starts the vault when navigated to.</summary>
    protected override void OnNavigatedTo(NavigatedToEventArgs args)
    {
        base.OnNavigatedTo(args);
        _viewModel.ResetPrivacy();
        _viewModel.Invalidate();
        if (Application.Current is App app)
        {
            app.Backgrounded -= _viewModel.Lock;
            app.Backgrounded += _viewModel.Lock;
        }
        var visitRevision = _viewModel.VisitRevision;
        this.BeginPageLoad(async () =>
        {
            await ProfileImagePicker.ProtectExistingAsync();
            // A page already left must not raise the unlock prompt over another screen.
            if (visitRevision == _viewModel.VisitRevision)
                await _viewModel.EnterAsync();
        });
    }

    /// <summary>Releases the page when navigated away from.</summary>
    protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
    {
        // A sheet left open by a navigation away answers as a skip, so the pending add never hangs.
        PhotoDetailsSheet.DismissIfPending();
        if (Application.Current is App app)
            app.Backgrounded -= _viewModel.Lock;
        _viewModel.RetireVisit();
        base.OnNavigatedFrom(args);
    }

    /// <summary>Closes the open sheet before leaving the page.</summary>
    protected override bool OnBackButtonPressed()
    {
        if (PhotoDetailsSheet.IsOpen)
        {
            PhotoDetailsSheet.DismissIfPending();
            return true;
        }

        if (_viewModel.IsComparisonOpen)
        {
            _viewModel.CloseComparisonCommand.Execute(null);
            return true;
        }

        if (_viewModel.IsSampleAlbumVisible)
        {
            _viewModel.CloseSampleAlbumCommand.Execute(null);
            return true;
        }

        return base.OnBackButtonPressed();
    }

    /// <summary>Adds a progress photo, guarding against a second tap while the first is still running.</summary>
    private async void OnAddPhotoClicked(object? sender, EventArgs e)
    {
        if (_isAddingPhoto)
            return;

        _isAddingPhoto = true;
        AddPhotoButton.IsEnabled = false;
        var visitRevision = _viewModel.VisitRevision;
        var accountRevision = _viewModel.AccountRevision;
        string? rawPath = null;
        var saved = false;
        var cleanupSucceeded = false;
        try
        {
            rawPath = await ProfileImagePicker.PickAndStoreAsync("vault", true);
            if (string.IsNullOrWhiteSpace(rawPath) || !_viewModel.IsCurrentVisit(visitRevision, accountRevision))
                return;

            // One in-app sheet asks for both optional values: the native prompts it replaces sat
            // under the keyboard and split one decision across two system alerts.
            var details = await PhotoDetailsSheet.ShowAsync();
            if (!_viewModel.IsCurrentVisit(visitRevision, accountRevision)) return;

            // A refused upload is retried from here with the same chosen file, or cancelled with one
            // plain sentence. The raw failure never reaches the reader.
            while (true)
            {
                try
                {
                    saved = await _viewModel.AddPhotoAsync(rawPath, DateTime.Today, details.WeightKg, details.Note,
                        visitRevision, accountRevision);
                    if (!_viewModel.IsCurrentVisit(visitRevision, accountRevision)) return;
                    if (!saved)
                        throw new InvalidOperationException("The photo was not saved.");
                    break;
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"[PhotoVault] Photo add failed ({ex.GetType().Name}).");
                    if (!_viewModel.IsCurrentVisit(visitRevision, accountRevision)) return;
                    var retry = await DisplayAlertAsync(
                        UiTextCatalog.Get("Profile_PhotoJourney_Title"),
                        UiTextCatalog.Get("Profile_PhotoVault_AddPhotoFailed"),
                        UiTextCatalog.Get("Dashboard_Shared_Retry"),
                        UiTextCatalog.Get("Common_Cancel"));
                    if (!_viewModel.IsCurrentVisit(visitRevision, accountRevision)) return;
                    if (retry) continue;

                    _viewModel.ShowPhotoNotAddedStatus();
                    return;
                }
            }

            if (_viewModel.IsLoadError)
                await DisplayAlertAsync(
                    UiTextCatalog.Get("Profile_PhotoJourney_Title"),
                    UiTextCatalog.TranslateRuntimeText("The photo was saved, but the vault could not refresh. Reopen it to view the photo."),
                    UiTextCatalog.Get("Profile_Privacy_Ok"));
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[PhotoVault] Photo add flow failed ({ex.GetType().Name}).");
            if (!saved && !string.IsNullOrWhiteSpace(rawPath))
                try { File.Delete(rawPath); cleanupSucceeded = true; }
                catch (Exception cleanupEx)
                {
                    Trace.WriteLine($"[PhotoVault] Photo cleanup failed ({cleanupEx.GetType().Name}).");
                    if (!_viewModel.IsCurrentVisit(visitRevision, accountRevision)) return;
                    await DisplayAlertAsync(
                        UiTextCatalog.Get("Profile_PhotoJourney_Title"),
                        UiTextCatalog.TranslateRuntimeText(
                            "The photo could not be saved, and its local copy could not be removed. Please try again."),
                        UiTextCatalog.Get("Profile_Privacy_Ok"));
                    return;
                }

            if (_viewModel.IsCurrentVisit(visitRevision, accountRevision)) await DisplayAlertAsync(
                UiTextCatalog.Get("Profile_PhotoJourney_Title"),
                UiTextCatalog.Get("Profile_PhotoVault_AddPhotoFailed"),
                UiTextCatalog.Get("Profile_Privacy_Ok"));
        }
        finally
        {
            if (!saved && !cleanupSucceeded && !string.IsNullOrWhiteSpace(rawPath))
            {
                try { File.Delete(rawPath); }
                catch (Exception ex) { Trace.WriteLine($"[PhotoVault] Retired photo cleanup failed ({ex.GetType().Name})."); }
            }
            _isAddingPhoto = false;
            AddPhotoButton.IsEnabled = true;
        }
    }
}
