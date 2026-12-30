using Foundation;
using LocalAuthentication;
using MuscleCuties.UI.Services.Privacy;

namespace MuscleCuties.UI;

/// <summary>The device-owner check through LocalAuthentication: biometrics first, device passcode as fallback.</summary>
public sealed class LocalDeviceAuthenticator : IDeviceAuthenticator
{
    /// <summary>What unlocking will really use. Biometrics that are not enrolled or not allowed count as passcode.</summary>
    public DeviceUnlockMethod Method
    {
        get
        {
            using var context = new LAContext();
            if (context.CanEvaluatePolicy(LAPolicy.DeviceOwnerAuthenticationWithBiometrics, out _))
            {
                return context.BiometryType switch
                {
                    LABiometryType.FaceId => DeviceUnlockMethod.FaceId,
                    LABiometryType.TouchId => DeviceUnlockMethod.TouchId,
                    _ => DeviceUnlockMethod.Passcode
                };
            }

            // Only a missing passcode means there is nothing to lock with; any other refusal stays locked.
            return !context.CanEvaluatePolicy(LAPolicy.DeviceOwnerAuthentication, out var error)
                   && error?.Code == (long)LAStatus.PasscodeNotSet
                ? DeviceUnlockMethod.None
                : DeviceUnlockMethod.Passcode;
        }
    }

    /// <summary>Shows the system prompt. Cancel, failure and lockout answer false.</summary>
    public async Task<bool> AuthenticateAsync(string reason, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var context = new LAContext();
        using var registration = cancellationToken.Register(context.Invalidate);
        var (success, _) = await context.EvaluatePolicyAsync(LAPolicy.DeviceOwnerAuthentication, reason);
        return success;
    }
}
