using MuscleCuties.UI.Models.UI.Profile;
using MuscleCuties.UI.Services.Privacy;
using MuscleCuties.UI.ViewModels.Common;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Profile.PhotoVault;
using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;

namespace MuscleCuties.UI.ViewModels.Profile;

/// <summary>One saved tile: identity, date, phase and whether a picture exists. No image path, notes or weight.</summary>
public sealed record PhotoVaultSnapshotEntry(int Id, DateTime Date, bool IsImageAvailable, CyclePhase Phase);

/// <summary>The saved copy of the vault frame: its counts and dates. Pictures are never saved here; they come from the
/// encrypted thumbnail cache after the server answers.</summary>
public sealed record PhotoVaultSnapshot(CyclePhase CurrentPhase, IReadOnlyList<PhotoVaultSnapshotEntry> Photos);

/// <summary>
///     Photo vault state: the stored photos, the selected comparison, and the privacy toggles.
/// </summary>
public partial class PhotoJourneyVaultViewModel : ObservableObject, IPageLoadAware, IDisposable
{
    private readonly AppPageLoadGate _loadGate = new(AppPageLoadGate.PageFreshnessWindow);
    private readonly Func<Task> _navigateBackAsync;
    private readonly IPhotoVaultUseCase _useCase;
    private readonly Func<int> _accountRevisionProvider;
    private readonly Func<CancellationToken> _accountCancellationProvider;
    private CancellationTokenSource _visitCancellation = new();
    private bool _disposed;
    private int? _firstComparisonId;
    private int? _secondComparisonId;
    private int _privacyRevision;
    private int _visitRevision;
    private readonly PhotoLock _photoLock;
    private readonly CachedScreen<PhotoVaultSnapshot>? _snapshot;
    private readonly Func<CancellationToken, Task<Guid?>>? _accountIdProvider;
    private PhotoLockStatus? _lockStatus;
    private CancellationTokenRegistration _accountLock;
    private int _lockRevision;
    private int _unlockedAccountRevision;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnlocked))]
    [NotifyPropertyChangedFor(nameof(ShowLockPanel))]
    private bool _isLocked = true;
    [ObservableProperty] private CyclePhase _currentPhase = CyclePhase.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPageLoading))]
    private bool _isBusy;

    [ObservableProperty] private bool _isEmpty;

    [ObservableProperty] private bool _isLoadError;
    [ObservableProperty] private bool _isPrivacyBlurEnabled = true;
    [ObservableProperty] private ObservableCollection<PhotoVaultItem> _photos = new();
    [ObservableProperty] private int _totalPhotosCount;
    [ObservableProperty] private bool _isComparisonOpen;
    [ObservableProperty] private string? _comparisonFirstImagePath;
    [ObservableProperty] private string? _comparisonSecondImagePath;
    [ObservableProperty] private string _comparisonFirstDateText = string.Empty;
    [ObservableProperty] private string _comparisonSecondDateText = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isStatusError;
    [ObservableProperty] private string _comparisonSelectionBannerText = string.Empty;
    [ObservableProperty] private bool _hasPendingComparisonSelection;

    /// <summary>Takes the photo use case, the back navigation callback and the photo lock.</summary>
    public PhotoJourneyVaultViewModel(
        IPhotoVaultUseCase useCase,
        Func<Task> navigateBackAsync,
        PhotoLock photoLock,
        Func<int>? accountRevisionProvider = null,
        Func<CancellationToken>? accountCancellationProvider = null,
        Func<Task>? openPrivacyAsync = null,
        ILocalCacheService? snapshotCache = null,
        TimeProvider? timeProvider = null,
        Func<CancellationToken, Task<Guid?>>? accountIdProvider = null)
    {
        _accountIdProvider = accountIdProvider;
        _snapshot = snapshotCache is null
            ? null
            : new CachedScreen<PhotoVaultSnapshot>(snapshotCache, timeProvider ?? TimeProvider.System,
                "profile-photo-vault", schemaVersion: 1);
        _useCase = useCase;
        _photoLock = photoLock;
        _navigateBackAsync = navigateBackAsync;
        _accountRevisionProvider = accountRevisionProvider ?? (() => 0);
        _accountCancellationProvider = accountCancellationProvider ?? (() => CancellationToken.None);

        UnlockCommand = new AsyncRelayCommand(UnlockAsync);
        LoadDataCommand = new AsyncRelayCommand(() => _loadGate.RunAsync(LoadPhotosCoreAsync, this));
        TogglePrivacyBlurCommand = new RelayCommand(TogglePrivacyBlur);
        ToggleItemRevealCommand = new RelayCommand<PhotoVaultItem>(ToggleItemReveal);
        DeletePhotoCommand = new AsyncRelayCommand<PhotoVaultItem>(DeletePhotoAsync);
        SelectFirstComparisonPhotoCommand = new AsyncRelayCommand<PhotoVaultItem>(item => SelectComparisonPhotoAsync(item, true));
        SelectSecondComparisonPhotoCommand = new AsyncRelayCommand<PhotoVaultItem>(item => SelectComparisonPhotoAsync(item, false));
        CloseComparisonCommand = new RelayCommand(ResetComparison);
        NavigateBackCommand = new AsyncRelayCommand(NavigateBackAsync);
        OpenPrivacySettingsCommand = new AsyncRelayCommand(openPrivacyAsync ?? (() => Task.CompletedTask));
    }

    /// <summary>Opens the privacy settings page.</summary>
    public AsyncRelayCommand OpenPrivacySettingsCommand { get; }

    /// <summary>Asks the device owner to open the photos.</summary>
    public AsyncRelayCommand UnlockCommand { get; }
    /// <summary>True once the photos may be shown.</summary>
    public bool IsUnlocked => !IsLocked;
    /// <summary>The locked panel waits for the first read, so an unlocked page never flashes it.</summary>
    public bool ShowLockPanel => IsLocked && _lockStatus is not null;
    /// <summary>True when the device has no passcode, so nothing can be locked.</summary>
    public bool IsLockUnavailable => _lockStatus?.State == PhotoLockState.Unavailable;
    /// <summary>Says there is no passcode above photos that are already stored.</summary>
    public bool ShowNoPasscodeNotice => IsLockUnavailable && !IsEmpty;
    /// <summary>The reassurance card heading, matching the real lock.</summary>
    public string LockCardTitle => _lockStatus is { } status ? PhotoLockText.CardTitle(status) : string.Empty;
    /// <summary>The reassurance card text, matching the real lock.</summary>
    public string LockCardBody => _lockStatus is { } status ? PhotoLockText.CardBody(status) : string.Empty;

    /// <summary>The blur control names what tapping it will do, rather than the state it is in.</summary>
    public string PrivacyBlurButtonText => IsPrivacyBlurEnabled ? "Reveal All" : "Blur All";
    /// <summary>True when a status message is shown.</summary>
    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);
    /// <summary>Comparing needs two photos whose files are still on the device, so a missing file cannot open a comparison</summary>
    /// against a blank half.</summary>
    public bool CanComparePhotos => Photos.Count(p => p.IsImageAvailable) >= 2;
    /// <summary>Shows or hides the privacy blur.</summary>
    public RelayCommand TogglePrivacyBlurCommand { get; }
    /// <summary>Reveals or hides one photo.</summary>
    public RelayCommand<PhotoVaultItem> ToggleItemRevealCommand { get; }
    /// <summary>Deletes a photo.</summary>
    public AsyncRelayCommand<PhotoVaultItem> DeletePhotoCommand { get; }
    /// <summary>Chooses the first comparison photo.</summary>
    public AsyncRelayCommand<PhotoVaultItem> SelectFirstComparisonPhotoCommand { get; }
    /// <summary>Chooses the second comparison photo.</summary>
    public AsyncRelayCommand<PhotoVaultItem> SelectSecondComparisonPhotoCommand { get; }
    /// <summary>Closes the comparison.</summary>
    public RelayCommand CloseComparisonCommand { get; }
    /// <summary>Returns to the previous page.</summary>
    public AsyncRelayCommand NavigateBackCommand { get; }

    /// <summary>The first-load indicator; reloading the vault keeps the grid on screen.</summary>
    public bool IsPageLoading => _loadGate.IsLoading(IsBusy);

    /// <summary>Loads the photos.</summary>
    public AsyncRelayCommand LoadDataCommand { get; }

    /// <summary>The four decorative tile captions, not photo dates.</summary>
    public IReadOnlyList<string> SampleTileLabels =>
        Enumerable.Range(1, 4).Select(i => MuscleCuties.UI.Services.Localization.UiTextCatalog.Format("Profile_Bloom_SampleAlbumTileFormat", i)).ToArray();

    /// <summary>B38: shows the illustration-only sample album; it reads and writes no photo or album data.</summary>
    [ObservableProperty] private bool _isSampleAlbumVisible;

    /// <summary>Opens the sample album from the empty private photos.</summary>
    [RelayCommand]
    private void OpenSampleAlbum() => IsSampleAlbumVisible = IsEmpty;

    /// <summary>Returns from the sample album to the private photos.</summary>
    [RelayCommand]
    private void CloseSampleAlbum() => IsSampleAlbumVisible = false;

    /// <summary>Reports a cancelled add in one quiet line, so the screen answers the tap without an alert that
    /// repeats the failure.</summary>
    internal void ShowPhotoNotAddedStatus()
    {
        IsStatusError = false;
        StatusMessage = UiTextCatalog.Get("Profile_PhotoVault_AddPhotoCanceled");
    }

    /// <summary>Marks the vault stale so the next appearance reloads it after a photo was added elsewhere.</summary>
    public void Invalidate()
    {
        _loadGate.MarkStale();
    }

    /// <summary>Identifies the current visit, so a delayed picker or confirmation cannot act after leaving.</summary>
    internal int VisitRevision => _visitRevision;
    internal int AccountRevision => _accountRevisionProvider();
    internal bool IsCurrentVisit(int visitRevision, int accountRevision) =>
        visitRevision == _visitRevision && accountRevision == _accountRevisionProvider();

    /// <summary>Opens the photos on arrival: straight away when no lock applies, otherwise after one prompt.</summary>
    internal Task EnterAsync() => UnlockAsync();

    private async Task UnlockAsync()
    {
        var visitRevision = _visitRevision;
        var accountRevision = _accountRevisionProvider();
        var lockRevision = _lockRevision;
        bool IsStillWanted() => IsCurrentVisit(visitRevision, accountRevision) && lockRevision == _lockRevision;

        var status = await _photoLock.ReadAsync();
        if (!IsStillWanted()) return;
        SetLockStatus(status);
        if (!IsLocked) return;
        if (status.State == PhotoLockState.On &&
            !await _photoLock.AuthenticateAsync("Profile_PhotoLock_UnlockReason", _visitCancellation.Token))
            return;
        if (!IsStillWanted()) return;

        _unlockedAccountRevision = accountRevision;
        _accountLock = _accountCancellationProvider().Register(ForceLock);
        IsLocked = false;
        _loadGate.MarkStale();
        await LoadDataCommand.ExecuteAsync(null);
    }

    private void SetLockStatus(PhotoLockStatus status)
    {
        _lockStatus = status;
        OnPropertyChanged(nameof(ShowLockPanel));
        OnPropertyChanged(nameof(IsLockUnavailable));
        OnPropertyChanged(nameof(ShowNoPasscodeNotice));
        OnPropertyChanged(nameof(LockCardTitle));
        OnPropertyChanged(nameof(LockCardBody));
    }

    /// <summary>Locks when the app goes to the background. A pending photo add keeps its visit, so the
    /// picked photo is still saved.</summary>
    internal void Lock()
    {
        if (_lockStatus?.State == PhotoLockState.Off || _photoLock.Method == DeviceUnlockMethod.None)
            return;
        ForceLock();
    }

    /// <summary>Drops every photo from the screen and discards anything still loading.</summary>
    private void ForceLock()
    {
        _lockRevision++;
        _accountLock.Unregister();
        IsLocked = true;
        _loadGate.MarkStale();
        ResetPrivacy();
        Photos = new ObservableCollection<PhotoVaultItem>();
        TotalPhotosCount = 0;
        IsBusy = false;
        IsLoadError = false;
        StatusMessage = string.Empty;
    }

    /// <summary>Retires pending actions and hides the previous visit's private content.</summary>
    internal void RetireVisit()
    {
        _visitRevision++;
        var previousCancellation = _visitCancellation;
        _visitCancellation = new CancellationTokenSource();
        previousCancellation.Cancel();
        previousCancellation.Dispose();
        ForceLock();
    }

    /// <summary>Reloads the grid and re-applies the privacy defaults, so a reload never inherits a reveal from the previous</summary>
    /// visit.</summary>
    private async Task LoadPhotosCoreAsync()
    {
        // Photos are not even requested while locked or for an account that did not unlock.
        if (IsLocked || _unlockedAccountRevision != _accountRevisionProvider()) return;
        ResetPrivacy();
        ResetComparison();
        StatusMessage = string.Empty;
        IsStatusError = false;
        var revision = _privacyRevision;
        var accountRevision = _accountRevisionProvider();
        // The saved frame is read only here, after the lock check above has passed.
        var scope = await ScopeAsync();
        var hasCopy = false;
        IsBusy = true;
        try
        {
            if (_snapshot is not null && scope is not null)
            {
                var saved = await _snapshot.HydrateAsync(scope);
                if (revision != _privacyRevision || accountRevision != _accountRevisionProvider()) return;
                if (saved is not null)
                {
                    hasCopy = true;
                    ApplySavedFrame(saved);
                    IsBusy = false;
                }
            }
            if (!hasCopy)
            {
                Photos = new ObservableCollection<PhotoVaultItem>();
                TotalPhotosCount = 0;
            }

            PhotoVaultLoadResult result;
            try
            {
                result = await _useCase.LoadAsync();
            }
            catch (Exception) when (hasCopy)
            {
                // Offline or failed with a saved frame on screen: keep the frame quietly.
                return;
            }

            if (revision != _privacyRevision || accountRevision != _accountRevisionProvider()) return;
            if (_snapshot is not null && scope is not null)
            {
                var copy = ToSnapshot(result);
                await _snapshot.RefreshAsync(scope, _ => Task.FromResult(copy));
            }
            ApplyLoaded(result);
        }
        finally
        {
            if (revision == _privacyRevision && accountRevision == _accountRevisionProvider()) IsBusy = false;
        }
    }

    /// <summary>Paints the saved frame: counts, dates and placeholders. No picture is loaded from it.</summary>
    private void ApplySavedFrame(PhotoVaultSnapshot saved)
    {
        CurrentPhase = saved.CurrentPhase;
        Photos = new ObservableCollection<PhotoVaultItem>(saved.Photos.Select(e => new PhotoVaultItem
        {
            Id = e.Id,
            ImagePath = string.Empty,
            IsImageAvailable = e.IsImageAvailable,
            Date = e.Date,
            Phase = e.Phase,
            IsRevealed = false
        }));
        TotalPhotosCount = Photos.Count;
        IsEmpty = Photos.Count == 0;
        OnPropertyChanged(nameof(CanComparePhotos));
        OnPropertyChanged(nameof(ShowNoPasscodeNotice));
    }

    /// <summary>The server's vault: pictures, notes and weights as before.</summary>
    private void ApplyLoaded(PhotoVaultLoadResult result)
    {
        CurrentPhase = result.CurrentPhase;

        var items = result.Photos.Select(e => new PhotoVaultItem
        {
            Id = e.Id,
            ImagePath = e.ImagePath,
            IsImageAvailable = e.IsImageAvailable,
            Date = e.Date,
            WeightKg = e.WeightKg,
            Notes = e.Notes,
            Phase = e.Phase,
            IsRevealed = false
        }).ToList();

        Photos = new ObservableCollection<PhotoVaultItem>(items);
        TotalPhotosCount = Photos.Count;
        IsEmpty = Photos.Count == 0;
        OnPropertyChanged(nameof(CanComparePhotos));
        OnPropertyChanged(nameof(ShowNoPasscodeNotice));
    }

    private static PhotoVaultSnapshot ToSnapshot(PhotoVaultLoadResult result) => new(result.CurrentPhase,
        result.Photos.Select(e => new PhotoVaultSnapshotEntry(e.Id, e.Date, e.IsImageAvailable, e.Phase)).ToList());

    private async Task<ScreenScope?> ScopeAsync()
    {
        if (_accountIdProvider is null)
            return null;
        var accountId = await _accountIdProvider(CancellationToken.None);
        return accountId is { } id && id != Guid.Empty ? new ScreenScope(id) : null;
    }

    /// <summary>Reveals or blurs the whole grid at once; a photo with no file stays hidden either way.</summary>
    private void TogglePrivacyBlur()
    {
        IsPrivacyBlurEnabled = !IsPrivacyBlurEnabled;
        foreach (var photo in Photos) photo.IsRevealed = !IsPrivacyBlurEnabled && photo.IsImageAvailable;
    }

    /// <summary>Applies the blur change to every photo.</summary>
    partial void OnIsPrivacyBlurEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(PrivacyBlurButtonText));
    }

    /// <summary>Flips one photo and re-derives whether the grid still counts as fully blurred, so the global control stays</summary>
    /// honest after a single reveal.</summary>
    private void ToggleItemReveal(PhotoVaultItem? item)
    {
        if (item is null || !item.IsImageAvailable || !Photos.Contains(item)) return;
        item.IsRevealed = !item.IsRevealed;
        IsPrivacyBlurEnabled = Photos.All(photo => !photo.IsRevealed);
    }

    /// <summary>Re-blurs every photo, closes the comparison and bumps the privacy revision, which makes any image load</summary>
    /// still in flight for a revealed photo discard its result.</summary>
    public void ResetPrivacy()
    {
        _privacyRevision++;
        IsPrivacyBlurEnabled = true;
        foreach (var photo in Photos) photo.IsRevealed = false;
        ResetComparison();
    }

    /// <summary>Fills one of the two comparison slots and renders the pair; it refuses a photo that is gone, so a deleted</summary>
    /// photo cannot be compared.</summary>
    private async Task SelectComparisonPhotoAsync(PhotoVaultItem? item, bool isFirst)
    {
        if (item is null || !item.IsImageAvailable || !Photos.Contains(item)) return;
        StatusMessage = string.Empty;
        IsStatusError = false;
        _privacyRevision++;
        if (isFirst) _firstComparisonId = item.Id;
        else _secondComparisonId = item.Id;

        if (_firstComparisonId is { } sameFirst && _secondComparisonId is { } sameSecond && sameFirst == sameSecond)
        {
            if (isFirst) _secondComparisonId = null;
            else _firstComparisonId = null;
            IsStatusError = true;
            StatusMessage = UiTextCatalog.Get("Profile_PhotoVault_ComparePickDifferent");
        }

        SyncComparisonSelectionState();
        ResetComparisonImages();
        if (_firstComparisonId is not { } firstId || _secondComparisonId is not { } secondId)
            return;

        var revision = _privacyRevision;
        var accountRevision = _accountRevisionProvider();
        try
        {
            var comparison = await _useCase.CompareAsync(firstId, secondId);
            if (revision != _privacyRevision || accountRevision != _accountRevisionProvider()) return;
            if (comparison is null)
            {
                IsStatusError = true;
                StatusMessage = UiTextCatalog.Get("Profile_PhotoVault_CompareFailed");
                return;
            }

            ComparisonFirstImagePath = comparison.First.ImagePath;
            ComparisonSecondImagePath = comparison.Second.ImagePath;
            var firstItem = Photos.FirstOrDefault(p => p.Id == firstId);
            var secondItem = Photos.FirstOrDefault(p => p.Id == secondId);
            ComparisonFirstDateText = firstItem?.DateFormatted ?? UiTextCatalog.Get("Profile_PhotoJourney_FirstComparisonLabel");
            ComparisonSecondDateText = secondItem?.DateFormatted ?? UiTextCatalog.Get("Profile_PhotoJourney_SecondComparisonLabel");
            HasPendingComparisonSelection = false;
            IsComparisonOpen = true;
        }
        catch (Exception ex)
        {
            if (revision != _privacyRevision || accountRevision != _accountRevisionProvider()) return;
            Trace.WriteLine($"[PhotoJourneyVaultViewModel] Compare failed ({ex.GetType().Name}).");
            IsStatusError = true;
            StatusMessage = UiTextCatalog.Get("Profile_PhotoVault_CompareFailed");
        }
    }

    /// <summary>Marks which rows are currently chosen for comparison, using the same revision the images did.</summary>
    private void SyncComparisonSelectionState()
    {
        foreach (var photo in Photos)
        {
            photo.IsSelectedFirst = _firstComparisonId == photo.Id;
            photo.IsSelectedSecond = _secondComparisonId == photo.Id;
        }

        var selectedId = _firstComparisonId ?? _secondComparisonId;
        var hasOneSelected = (_firstComparisonId.HasValue ^ _secondComparisonId.HasValue) && selectedId.HasValue;
        HasPendingComparisonSelection = hasOneSelected;
        if (hasOneSelected && Photos.FirstOrDefault(p => p.Id == selectedId!.Value) is { } chosen)
        {
            ComparisonSelectionBannerText = UiTextCatalog.Format(
                "Profile_PhotoVault_CompareSelectionFormat", chosen.DateFormatted);
        }
        else
        {
            ComparisonSelectionBannerText = string.Empty;
        }
    }

    /// <summary>Forgets both comparison selections and the rendered pair.</summary>
    private void ResetComparison()
    {
        _privacyRevision++;
        _firstComparisonId = null;
        _secondComparisonId = null;
        SyncComparisonSelectionState();
        ResetComparisonImages();
    }

    /// <summary>Closes the comparison view and drops both rendered images.</summary>
    private void ResetComparisonImages()
    {
        IsComparisonOpen = false;
        ComparisonFirstImagePath = null;
        ComparisonSecondImagePath = null;
    }

    /// <summary>Adds a photo with the phase it was taken in and reloads the grid, reporting whether it was stored so the</summary>
    /// caller can keep the picker's result.</summary>
    internal async Task<bool> AddPhotoAsync(string imagePath, DateTime date, double? weightKg, string notes, int visitRevision, int accountRevision)
    {
        if (!IsCurrentVisit(visitRevision, accountRevision)) return false;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            _visitCancellation.Token, _accountCancellationProvider());
        var added = await _useCase.AddAsync(new AddPhotoVaultEntryRequest(
            imagePath, date, weightKg, notes, CurrentPhase), cancellation.Token);
        if (!added)
            return false;

        // A stored photo belongs to the original account even if the page was left while saving.
        if (!IsCurrentVisit(visitRevision, accountRevision)) return true;

        Invalidate();
        try
        {
            await LoadDataCommand.ExecuteAsync(null);
            if (!IsCurrentVisit(visitRevision, accountRevision)) return true;
            if (Photos.FirstOrDefault() is { IsImageAvailable: true } newest)
            {
                newest.IsRevealed = true;
                IsPrivacyBlurEnabled = false;
            }
            IsLoadError = false;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[PhotoJourneyVaultViewModel] Post-add reload failed ({ex.GetType().Name}).");
            if (IsCurrentVisit(visitRevision, accountRevision)) IsLoadError = true;
        }
        return true;
    }

    /// <summary>Deletes one photo and reloads, refusing while another write is running or when the row no longer exists.</summary>
    private async Task DeletePhotoAsync(PhotoVaultItem? item)
    {
        if (item is null || IsBusy || !Photos.Contains(item)) return;
        var visitRevision = _visitRevision;
        var accountRevision = _accountRevisionProvider();
        var lockRevision = _lockRevision;

        if (Shell.Current is { } shell)
        {
            var confirmed = await shell.DisplayAlertAsync(
                UiTextCatalog.Get("Profile_PhotoVault_DeleteConfirmTitle"),
                UiTextCatalog.Get("Profile_PhotoVault_DeleteConfirmMessage"),
                UiTextCatalog.Get("Common_Delete"),
                UiTextCatalog.Get("Common_Cancel"));
            if (!confirmed || !IsCurrentVisit(visitRevision, accountRevision) || lockRevision != _lockRevision)
                return;
        }

        IsBusy = true;
        StatusMessage = string.Empty;
        IsStatusError = false;
        try
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
                _visitCancellation.Token, _accountCancellationProvider());
            var deleted = await _useCase.DeleteAsync(item.Id, cancellation.Token);
            if (!IsCurrentVisit(visitRevision, accountRevision)) return;
            if (deleted)
            {
                ResetComparison();
                Photos.Remove(item);
                TotalPhotosCount = Photos.Count;
                IsEmpty = Photos.Count == 0;
                OnPropertyChanged(nameof(CanComparePhotos));
                StatusMessage = UiTextCatalog.Get("Profile_PhotoVault_DeletedStatus");
            }
            else
            {
                IsStatusError = true;
                StatusMessage = UiTextCatalog.Get("Profile_PhotoVault_DeleteFailed");
            }
        }
        catch (Exception ex)
        {
            if (!IsCurrentVisit(visitRevision, accountRevision)) return;
            Trace.WriteLine($"[PhotoJourneyVaultViewModel] Delete failed ({ex.GetType().Name}).");
            IsStatusError = true;
            StatusMessage = UiTextCatalog.Get("Profile_PhotoVault_DeleteFailed");
        }
        finally
        {
            if (IsCurrentVisit(visitRevision, accountRevision)) IsBusy = false;
        }
    }

    /// <summary>Leaves the vault through the navigation the page was given.</summary>
    private Task NavigateBackAsync()
    {
        return _navigateBackAsync();
    }

    /// <summary>Releases the view model's subscriptions.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _accountLock.Unregister();
        _visitCancellation.Cancel();
        _visitCancellation.Dispose();
        _loadGate.Dispose();
        GC.SuppressFinalize(this);
    }
}
