using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using System.Diagnostics.CodeAnalysis;
using MuscleCuties.UI.Models.UI.Cycle;
using MuscleCuties.UI.Services.Dashboard;
using MuscleCuties.UI.Services.Localization;

namespace MuscleCuties.UI.ViewModels.Profile;

/// <summary>Drives the account-scoped phase visibility switch on the privacy page. Hiding clears the phase
/// immediately, showing waits for a fresh resolution, and the preview never names or colours a phase while
/// the account keeps it private.</summary>
public sealed class ProfilePhaseVisibilityViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly AdaptivePhaseContext _context;
    private readonly object _gate = new();
    private bool? _pendingVisible;
    private int _requestVersion;
    private bool _attached;
    private bool _disposed;
    private bool _pendingShow;

    /// <summary>Takes the shared phase context the switch reads and updates.</summary>
    public ProfilePhaseVisibilityViewModel(AdaptivePhaseContext context)
    {
        _context = context;
        SaveChoicesCommand = new AsyncRelayCommand(SaveChoicesAsync, () => HasPendingChoice);
    }

    /// <summary>Saves a waiting choice to show cycle details.</summary>
    public AsyncRelayCommand SaveChoicesCommand { get; }

    /// <summary>The switch position. Turning it off hides at once; turning it on waits for Save choices,
    /// so nothing private is revealed by a stray tap.</summary>
    public bool SwitchValue
    {
        get => _pendingShow || IsVisible;
        set
        {
            if (value == SwitchValue)
                return;

            _pendingShow = value && !IsVisible;
            if (!value && IsVisible)
                _ = SetVisibleAsync(false);
            else
                RaiseAll();
        }
    }

    /// <summary>True while a choice to show cycle details has not been saved.</summary>
    public bool HasPendingChoice => _pendingShow;

    /// <summary>Today's cycle day, only when cycle details are visible and the phase is known.</summary>
    public string CycleDayText => HasKnownVisiblePhase && _context.CurrentCycleDay > 0
        ? _context.CurrentCycleDay.ToString(CultureInfo.CurrentCulture)
        : string.Empty;

    /// <summary>Raised when the switch, preview or error text changes.</summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>True when phase styling is visible for the current account. Reflects the requested state
    /// while a write is in flight and the resolved context state otherwise.</summary>
    public bool IsVisible
    {
        get
        {
            lock (_gate)
            {
                if (_pendingVisible is { } pending)
                    return pending;
            }

            return !_context.IsHidden;
        }
        set
        {
            if (value == IsVisible)
                return;

            _ = SetVisibleAsync(value);
        }
    }

    /// <summary>True while the account keeps phase styling private.</summary>
    public bool IsHidden => !IsVisible;

    /// <summary>True only when a known phase is visible; hidden, unknown and unresolved stay neutral.</summary>
    public bool HasKnownVisiblePhase => IsVisible && _context.HasKnownPhase;

    /// <summary>The preview sentence: the current phase name only when it is visible, otherwise neutral.</summary>
    public string PreviewText
    {
        get
        {
            if (!IsVisible)
                return UiTextCatalog.Get("Profile_Privacy_PhaseVisibilityPreviewHidden");

            if (!_context.HasKnownPhase)
                return UiTextCatalog.Get("Profile_Privacy_PhaseVisibilityPreviewUnknown");

            return UiTextCatalog.Format(
                "Profile_Privacy_PhaseVisibilityPreviewFormat",
                UiTextCatalog.Get($"Dashboard_Phase_{_context.CurrentPhase}"));
        }
    }

    /// <summary>The shared adaptive asset key for the preview; neutral while private or unknown.</summary>
    public string PreviewAssetKey => HasKnownVisiblePhase
        ? CyclePhaseAssets.GetAssetKey(_context.CurrentPhase)
        : CyclePhaseAssets.NeutralAssetKey;

    /// <summary>The preview artwork; neutral mascot while private or unknown.</summary>
    public string PreviewImageSource => HasKnownVisiblePhase
        ? CyclePhaseAssets.GetIconSource(_context.CurrentPhase)
        : CyclePhaseAssets.Unknown;

    /// <summary>The spoken preview text, identical to the visible sentence so nothing leaks privately.</summary>
    public string PreviewAccessibilityText => PreviewText;

    /// <summary>The switch label.</summary>
    [SuppressMessage("Performance", "CA1822:Mark members as static",
        Justification = "Bound in the privacy page XAML.")]
    public string SwitchLabel => UiTextCatalog.Get("Profile_Privacy_PhaseVisibilitySwitch");

    /// <summary>The switch hint that explains hiding keeps the records.</summary>
    [SuppressMessage("Performance", "CA1822:Mark members as static",
        Justification = "Bound in the privacy page XAML.")]
    public string SwitchHint => UiTextCatalog.Get("Profile_Privacy_PhaseVisibilityHint");

    /// <summary>The persistence error shown when the preference write failed; it never names a phase.</summary>
    public string ErrorText => _context.PreferenceWriteFailed
        ? UiTextCatalog.Get("Profile_Privacy_PhaseVisibilityError")
        : string.Empty;

    /// <summary>True when the preference write failed.</summary>
    public bool HasError => !string.IsNullOrEmpty(ErrorText);

    /// <summary>Starts observing the shared context while the page is on screen.</summary>
    public void Attach()
    {
        if (_disposed || _attached)
            return;

        _context.Changed += OnContextChanged;
        _attached = true;
        RaiseAll();
    }

    /// <summary>Stops observing the shared context when the page leaves the screen.</summary>
    public void Detach()
    {
        if (!_attached)
            return;

        _context.Changed -= OnContextChanged;
        _attached = false;
        _pendingShow = false;
    }

    /// <summary>Hides or shows phase styling. Hiding clears the phase synchronously; showing resolves a
    /// fresh phase before anything is restored. False means the preference write failed.</summary>
    public async Task<bool> SetVisibleAsync(bool visible)
    {
        if (_disposed)
            return false;

        var version = Interlocked.Increment(ref _requestVersion);
        lock (_gate)
            _pendingVisible = visible;
        RaiseAll();

        bool saved;
        try
        {
            saved = await _context.SetHiddenAsync(!visible).ConfigureAwait(false);
        }
        catch
        {
            saved = false;
        }

        lock (_gate)
        {
            if (version == _requestVersion)
                _pendingVisible = null;
        }

        RaiseAll();
        return saved;
    }

    /// <summary>Stops observing the shared context.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Detach();
        GC.SuppressFinalize(this);
    }

    private void OnContextChanged(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        // Invalidation clears the account-bound state before a fresh resolution. A pending write belongs
        // to the previous state or account, so drop it and show the neutral/private state at once.
        if (_context.Outcome == AdaptivePhaseOutcome.Unresolved)
        {
            lock (_gate)
                _pendingVisible = null;
            // A choice made for the previous account or day is never applied to the next one.
            _pendingShow = false;
        }

        RaiseAll();
    }

    private async Task SaveChoicesAsync()
    {
        if (!_pendingShow)
            return;

        _pendingShow = false;
        await SetVisibleAsync(true);
    }

    private void RaiseAll()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsVisible)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsHidden)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasKnownVisiblePhase)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PreviewText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PreviewAssetKey)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PreviewImageSource)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PreviewAccessibilityText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ErrorText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasError)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SwitchValue)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasPendingChoice)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CycleDayText)));
        SaveChoicesCommand.NotifyCanExecuteChanged();
    }
}
