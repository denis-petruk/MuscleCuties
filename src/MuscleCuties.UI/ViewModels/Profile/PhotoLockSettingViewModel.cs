using MuscleCuties.UI.Services.Privacy;

namespace MuscleCuties.UI.ViewModels.Profile;

/// <summary>The "Lock private photos" switch on the privacy page. The choice applies at once.</summary>
public sealed class PhotoLockSettingViewModel(PhotoLock photoLock) : ObservableObject
{
    private PhotoLockStatus _status = new(PhotoLockState.On, DeviceUnlockMethod.Passcode);
    private bool _isKnown;
    private bool _isChanging;

    /// <summary>The switch position; it shows only what is really stored.</summary>
    public bool IsOn
    {
        get => _status.State == PhotoLockState.On;
        set
        {
            if (value != IsOn)
                _ = SetAsync(value);
        }
    }

    /// <summary>False until the lock is read, while a change runs, and when the device has no passcode.</summary>
    public bool CanChange => _isKnown && !_isChanging && _status.State != PhotoLockState.Unavailable;

    /// <summary>What the switch does on this device.</summary>
    public string Subtitle => _isKnown ? PhotoLockText.SettingSubtitle(_status) : string.Empty;

    /// <summary>Reads the stored choice and the device's unlock method.</summary>
    public async Task RefreshAsync()
    {
        _status = await photoLock.ReadAsync();
        _isKnown = true;
        RaiseAll();
    }

    /// <summary>Applies a new choice, then shows what was actually stored.</summary>
    public async Task SetAsync(bool enabled)
    {
        if (!CanChange)
            return;

        _isChanging = true;
        RaiseAll();
        // Leave the switch's own change callback first, so a refused change can move the thumb back.
        await Task.Yield();
        try
        {
            await photoLock.SetEnabledAsync(enabled);
        }
        finally
        {
            _isChanging = false;
            await RefreshAsync();
        }
    }

    private void RaiseAll()
    {
        OnPropertyChanged(nameof(IsOn));
        OnPropertyChanged(nameof(CanChange));
        OnPropertyChanged(nameof(Subtitle));
    }
}
