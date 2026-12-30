using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.Services.Profile;

namespace MuscleCuties.UI.Services.Privacy;

/// <summary>How the device owner can prove who they are. None means the device has no passcode.</summary>
public enum DeviceUnlockMethod
{
    None,
    Passcode,
    TouchId,
    FaceId
}

/// <summary>The device-owner check: Face ID or Touch ID with the device passcode as the fallback.</summary>
public interface IDeviceAuthenticator
{
    DeviceUnlockMethod Method { get; }
    Task<bool> AuthenticateAsync(string reason, CancellationToken cancellationToken = default);
}

/// <summary>Whether private photos are locked, left open by choice, or cannot be locked on this device.</summary>
public enum PhotoLockState
{
    On,
    Off,
    Unavailable
}

/// <summary>The lock as it really is on this device for the signed-in account.</summary>
public sealed record PhotoLockStatus(PhotoLockState State, DeviceUnlockMethod Method);

/// <summary>The private photo lock. It is on unless this account turned it off on this device; only the "off"
/// choice is stored, and anything that cannot be read counts as on.</summary>
public sealed class PhotoLock(
    IDeviceAuthenticator authenticator,
    IProtectedPhaseVisibilityStorage storage,
    Func<CancellationToken, Task<int>> userIdProvider)
{
    private const string KeyPrefix = "privacy.photos.lockoff.";
    private const string OffValue = "1";

    /// <summary>The device's current unlock method.</summary>
    public DeviceUnlockMethod Method => authenticator.Method;

    /// <summary>Reads the lock for the signed-in account.</summary>
    public async Task<PhotoLockStatus> ReadAsync(CancellationToken cancellationToken = default)
    {
        var method = authenticator.Method;
        if (method == DeviceUnlockMethod.None)
            return new PhotoLockStatus(PhotoLockState.Unavailable, method);

        try
        {
            var userId = await userIdProvider(cancellationToken);
            if (userId > 0 && await storage.GetAsync(KeyPrefix + userId, cancellationToken) == OffValue)
                return new PhotoLockStatus(PhotoLockState.Off, method);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Trace.WriteLine($"[PhotoLock] Setting read failed ({exception.GetType().Name}).");
        }

        return new PhotoLockStatus(PhotoLockState.On, method);
    }

    /// <summary>Asks the device owner to unlock. Cancel, failure and lockout all answer false.</summary>
    public async Task<bool> AuthenticateAsync(string reasonKey, CancellationToken cancellationToken = default)
    {
        try
        {
            return await authenticator.AuthenticateAsync(UiTextCatalog.Get(reasonKey), cancellationToken);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Stores the choice for the signed-in account. Turning the lock off needs the device owner.</summary>
    public async Task SetEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        if (authenticator.Method == DeviceUnlockMethod.None)
            return;

        try
        {
            var userId = await userIdProvider(cancellationToken);
            if (userId <= 0)
                return;

            if (enabled)
            {
                await storage.RemoveAsync(KeyPrefix + userId, cancellationToken);
            }
            else if (await AuthenticateAsync("Profile_PhotoLock_TurnOffReason", cancellationToken)
                     && userId == await userIdProvider(cancellationToken))
            {
                await storage.SetAsync(KeyPrefix + userId, OffValue, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Trace.WriteLine($"[PhotoLock] Setting write failed ({exception.GetType().Name}).");
        }
    }
}

/// <summary>Lock wording that names only what this device really uses.</summary>
public static class PhotoLockText
{
    /// <summary>The detail under the private photos row.</summary>
    public static string RowDetail(PhotoLockStatus status) => UiTextCatalog.Get(status switch
    {
        { State: PhotoLockState.Off } => "Profile_PhotoLock_Off",
        { State: PhotoLockState.Unavailable } => "Profile_PhotoLock_NoPasscodeTitle",
        { Method: DeviceUnlockMethod.FaceId } => "Profile_PhotoLock_FaceIdDetail",
        { Method: DeviceUnlockMethod.TouchId } => "Profile_PhotoLock_TouchIdDetail",
        _ => "Profile_PhotoLock_PasscodeDetail"
    });

    /// <summary>The heading of the reassurance card on the photo page.</summary>
    public static string CardTitle(PhotoLockStatus status) => UiTextCatalog.Get(status switch
    {
        { State: PhotoLockState.Off } => "Profile_PhotoLock_Off",
        { State: PhotoLockState.Unavailable } => "Profile_PhotoLock_NoPasscodeTitle",
        { Method: DeviceUnlockMethod.FaceId } => "Profile_PhotoLock_FaceIdTitle",
        { Method: DeviceUnlockMethod.TouchId } => "Profile_PhotoLock_TouchIdTitle",
        _ => "Profile_PhotoLock_PasscodeTitle"
    });

    /// <summary>The body of the reassurance card on the photo page.</summary>
    public static string CardBody(PhotoLockStatus status) => UiTextCatalog.Get(status.State switch
    {
        PhotoLockState.Off => "Profile_PhotoLock_OffBody",
        PhotoLockState.Unavailable => "Profile_PhotoLock_NoPasscodeBody",
        _ => "Profile_Bloom_PhotosFaceIdBody"
    });

    /// <summary>The line under the privacy toggle.</summary>
    public static string SettingSubtitle(PhotoLockStatus status) => UiTextCatalog.Get(status switch
    {
        { State: PhotoLockState.Unavailable } => "Profile_PhotoLock_NoPasscodeBody",
        { Method: DeviceUnlockMethod.FaceId } => "Profile_PhotoLock_FaceIdAsk",
        { Method: DeviceUnlockMethod.TouchId } => "Profile_PhotoLock_TouchIdAsk",
        _ => "Profile_PhotoLock_PasscodeAsk"
    });
}
