using System.Text.Json;

namespace MuscleCuties.Core.Services.Auth;

/// <summary>A verified but unfinished sign-up as it is kept between app starts.</summary>
public sealed record SavedRegistration(PendingRegistrationData Registration, string? FormDraft);

/// <summary>What the device still knows about an unfinished sign-up when the app starts.</summary>
public enum RegistrationResumeStatus
{
    None,
    Resumed,
    Expired
}

/// <summary>The outcome of a resume; the email is known only when there was something to resume.</summary>
public sealed record RegistrationResume(RegistrationResumeStatus Status, string Email = "");

/// <summary>Keeps one verified sign-up on this device, never its password. The verification still lets its holder
/// finish the sign-up, so the callbacks must write to the platform's secure storage and nowhere else.</summary>
public sealed class SavedRegistrationStore(
    Func<Task<string?>> readAsync,
    Func<string, Task> writeAsync,
    Action remove)
{
    /// <summary>Replaces the saved sign-up, leaving its password out.</summary>
    public Task SaveAsync(SavedRegistration registration) => writeAsync(JsonSerializer.Serialize(
        registration with { Registration = registration.Registration with { Password = null } }));

    /// <summary>Reads the saved sign-up, or nothing when there is none. An earlier version kept the password; such a
    /// copy is rewritten without it before anything else happens.</summary>
    public async Task<SavedRegistration?> LoadAsync()
    {
        var json = await readAsync().ConfigureAwait(false);
        var saved = string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<SavedRegistration>(json);
        if (saved?.Registration?.Password is null)
            return saved;

        saved = saved with { Registration = saved.Registration with { Password = null } };
        remove();
        await SaveAsync(saved).ConfigureAwait(false);
        return saved;
    }

    /// <summary>Forgets the saved sign-up.</summary>
    public void Clear() => remove();
}
