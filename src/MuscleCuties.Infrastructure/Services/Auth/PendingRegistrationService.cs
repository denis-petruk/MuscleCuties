using System.Diagnostics;
using MuscleCuties.Contracts.Account;
using MuscleCuties.Core.Models.Enums.Users;

namespace MuscleCuties.Core.Services.Auth;

/// <summary>Keeps one registration in progress: the details, the challenge and the code step's outcome.</summary>
/// <remarks>With a store, a verified email sign-up also survives an app restart until it completes, expires or is
/// cancelled; each of those ends in <see cref="Clear"/>, which removes the stored copy. The password is never stored.</remarks>
public sealed class PendingRegistrationService(
    SavedRegistrationStore? store = null,
    TimeProvider? timeProvider = null) : IPendingRegistrationService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private Task _storeWork = Task.CompletedTask;
    private string? _formDraft;
    private readonly object _syncRoot = new();
    private PendingRegistrationData? _currentRegistration;
    private StagedProfileData? _stagedProfile;

    public bool HasPendingRegistration
    {
        get
        {
            lock (_syncRoot)
            {
                return _currentRegistration is not null;
            }
        }
    }

    public bool IsVerified
    {
        get
        {
            lock (_syncRoot)
            {
                return _currentRegistration?.IsVerified == true;
            }
        }
    }

    public PendingRegistrationData? CurrentRegistration
    {
        get
        {
            lock (_syncRoot)
            {
                return _currentRegistration;
            }
        }
    }

    public StagedProfileData? StagedProfile
    {
        get
        {
            lock (_syncRoot)
            {
                return _stagedProfile;
            }
        }
    }

    /// <summary>Starts an email registration and holds it until the code is verified.</summary>
    public PendingRegistrationData StartEmailRegistration(string email, string username, string password,
        string? challengeId, string? privacyNoticeVersion = null, DateTimeOffset? privacyConsentAcceptedAtUtc = null)
    {
        lock (_syncRoot)
        {
            Clear();
            _currentRegistration = new PendingRegistrationData(
                email.Trim().ToLowerInvariant(),
                username.Trim(),
                password,
                UserCredentialType.Password,
                null,
                challengeId,
                null,
                false);
            if (privacyNoticeVersion is not null && privacyConsentAcceptedAtUtc is not null)
            {
                _currentRegistration = _currentRegistration with
                {
                    PrivacyNoticeVersion = privacyNoticeVersion,
                    PrivacyConsentAcceptedAtUtc = privacyConsentAcceptedAtUtc
                };
            }
            return _currentRegistration;
        }
    }

    /// <summary>Begins a registration from an Apple identity, where there is no password to stage.</summary>
    public void StartAppleRegistration(string appleUserId, string email, string username)
    {
        lock (_syncRoot)
        {
            Clear();
            _currentRegistration = new PendingRegistrationData(
                email.Trim().ToLowerInvariant(),
                username.Trim(),
                null,
                UserCredentialType.Apple,
                appleUserId.Trim(),
                null,
                null,
                true); // Native Apple authorization already verifies identity
        }
    }

    /// <summary>Records the new challenge after a resend, so the old one can no longer confirm the registration.</summary>
    public void UpdateChallengeId(string challengeId)
    {
        if (string.IsNullOrWhiteSpace(challengeId))
            throw new ArgumentException("A challenge session is required.", nameof(challengeId));

        lock (_syncRoot)
        {
            if (_currentRegistration is null || _currentRegistration.CredentialType != UserCredentialType.Password)
                throw new InvalidOperationException("No email registration is awaiting a challenge.");

            _currentRegistration = _currentRegistration with
            {
                ChallengeId = challengeId,
                VerificationToken = null,
                IsVerified = false
            };
        }
    }

    /// <summary>Marks a challenge confirmed, which is what allows the account to be created.</summary>
    public void ConfirmChallenge(string challengeId, string verificationToken)
    {
        lock (_syncRoot)
        {
            if (_currentRegistration is null)
                throw new InvalidOperationException("No pending registration found to confirm.");

            if (_currentRegistration.CredentialType != UserCredentialType.Password ||
                string.IsNullOrWhiteSpace(challengeId) ||
                string.IsNullOrWhiteSpace(verificationToken) ||
                string.IsNullOrWhiteSpace(_currentRegistration.ChallengeId) ||
                !string.Equals(_currentRegistration.ChallengeId, challengeId, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "A valid email challenge session and verification token are required.");

            _currentRegistration = _currentRegistration with
            {
                ChallengeId = challengeId,
                VerificationToken = verificationToken,
                IsVerified = true
            };
        }
    }

    /// <summary>Holds the profile answers until the account exists.</summary>
    public void StageProfile(StagedProfileData profile)
    {
        lock (_syncRoot)
        {
            _stagedProfile = profile;
        }
    }

    /// <summary>Stages the answers only for the registration the caller owns, so a stale page cannot overwrite a newer one.</summary>
    public bool TryStageProfile(PendingRegistrationData expectedRegistration, StagedProfileData profile)
    {
        lock (_syncRoot)
        {
            if (expectedRegistration is null || !ReferenceEquals(_currentRegistration, expectedRegistration))
                return false;

            _stagedProfile = profile;
            return true;
        }
    }

    // Compare the immutable snapshot under the same lock as the mutation. Even a
    // replacement with identical email/challenge values is a different session.
    /// <summary>Attaches the new challenge id to a pending registration.</summary>
    public bool TryUpdateChallengeId(PendingRegistrationData expectedRegistration, string challengeId,
        out PendingRegistrationData? updatedRegistration)
    {
        lock (_syncRoot)
        {
            updatedRegistration = null;
            if (expectedRegistration is null || !ReferenceEquals(_currentRegistration, expectedRegistration) ||
                expectedRegistration.CredentialType != UserCredentialType.Password ||
                string.IsNullOrWhiteSpace(challengeId) ||
                string.Equals(expectedRegistration.ChallengeId, challengeId, StringComparison.Ordinal))
                return false;

            UpdateChallengeId(challengeId);
            updatedRegistration = _currentRegistration;
            return true;
        }
    }

    /// <summary>Confirms the challenge only when it matches the pending registration.</summary>
    public bool TryConfirmChallenge(PendingRegistrationData expectedRegistration, string verificationToken,
        DateTimeOffset? verificationExpiresAtUtc = null)
    {
        lock (_syncRoot)
        {
            if (expectedRegistration is null || !ReferenceEquals(_currentRegistration, expectedRegistration) ||
                expectedRegistration.CredentialType != UserCredentialType.Password ||
                string.IsNullOrWhiteSpace(expectedRegistration.ChallengeId) ||
                string.IsNullOrWhiteSpace(verificationToken))
                return false;

            ConfirmChallenge(expectedRegistration.ChallengeId, verificationToken);
            _currentRegistration = _currentRegistration! with { VerificationExpiresAtUtc = verificationExpiresAtUtc };
            QueueSave();
            return true;
        }
    }

    /// <summary>Clears the pending registration only when it is the one the caller still holds.</summary>
    public bool TryClear(PendingRegistrationData expectedRegistration)
    {
        lock (_syncRoot)
        {
            if (expectedRegistration is null || !ReferenceEquals(_currentRegistration, expectedRegistration))
                return false;

            Clear();
            return true;
        }
    }

    /// <summary>Forgets the pending registration entirely, on the device too.</summary>
    public void Clear()
    {
        lock (_syncRoot)
        {
            _currentRegistration = null;
            _stagedProfile = null;
            _formDraft = null;
            QueueStoreWork(static saved =>
            {
                saved.Clear();
                return Task.CompletedTask;
            });
        }
    }

    public string? FormDraft
    {
        get
        {
            lock (_syncRoot)
            {
                return _formDraft;
            }
        }
    }

    /// <summary>Keeps the unfinished form beside the verified sign-up it belongs to.</summary>
    public Task SaveFormDraftAsync(string draft)
    {
        lock (_syncRoot)
        {
            if (_currentRegistration is not { IsVerified: true, CredentialType: UserCredentialType.Password })
                return Task.CompletedTask;

            _formDraft = draft;
            QueueSave();
            return _storeWork;
        }
    }

    public bool NeedsPassword
    {
        get
        {
            lock (_syncRoot)
            {
                return _currentRegistration is { IsVerified: true, CredentialType: UserCredentialType.Password } open &&
                       string.IsNullOrEmpty(open.Password);
            }
        }
    }

    /// <summary>Takes the password again. The server never saw the first one, so this one becomes the account's.</summary>
    public void SetPassword(string password)
    {
        lock (_syncRoot)
        {
            if (_currentRegistration is { IsVerified: true, CredentialType: UserCredentialType.Password } open)
                _currentRegistration = open with { Password = password };
        }
    }

    /// <summary>Forgets a sign-up whose verification ran out while the app was open or in the background.</summary>
    public bool TryExpire(out string email)
    {
        lock (_syncRoot)
        {
            email = string.Empty;
            if (_currentRegistration is not { IsVerified: true, VerificationExpiresAtUtc: { } expiresAt } open ||
                expiresAt > _timeProvider.GetUtcNow())
                return false;

            email = open.Email;
            Clear();
            return true;
        }
    }

    public Task WhenSavedAsync()
    {
        lock (_syncRoot)
        {
            return _storeWork;
        }
    }

    /// <summary>Reopens the kept sign-up. The server also refuses one made under an older privacy notice, so that
    /// counts as expired as well.</summary>
    public async Task<RegistrationResume> ResumeAsync()
    {
        if (TryExpire(out var expiredEmail))
            return new RegistrationResume(RegistrationResumeStatus.Expired, expiredEmail);
        // A startup that failed after resuming asks again with the sign-up already open.
        if (CurrentRegistration is { IsVerified: true, CredentialType: UserCredentialType.Password } open)
            return new RegistrationResume(RegistrationResumeStatus.Resumed, open.Email);
        if (store is null || HasPendingRegistration)
            return new RegistrationResume(RegistrationResumeStatus.None);

        await WhenSavedAsync().ConfigureAwait(false);
        SavedRegistration? saved;
        try
        {
            saved = await store.LoadAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[Registration] Saved sign-up unreadable ({exception.GetType().Name}).");
            Clear();
            return new RegistrationResume(RegistrationResumeStatus.None);
        }

        if (saved?.Registration is not { IsVerified: true } registration)
            return new RegistrationResume(RegistrationResumeStatus.None);

        if (registration.VerificationExpiresAtUtc is not { } expiresAt || expiresAt <= _timeProvider.GetUtcNow() ||
            registration.PrivacyNoticeVersion != PrivacyNotice.CurrentVersion)
        {
            Clear();
            await WhenSavedAsync().ConfigureAwait(false);
            return new RegistrationResume(RegistrationResumeStatus.Expired, registration.Email);
        }

        lock (_syncRoot)
        {
            if (_currentRegistration is not null)
                return new RegistrationResume(RegistrationResumeStatus.None);
            _currentRegistration = registration;
            _formDraft = saved.FormDraft;
        }
        return new RegistrationResume(RegistrationResumeStatus.Resumed, registration.Email);
    }

    private void QueueSave()
    {
        // Without a known expiry the kept sign-up would have no end date on the device.
        if (_currentRegistration is not { VerificationExpiresAtUtc: not null } registration)
            return;

        var saved = new SavedRegistration(registration, _formDraft);
        QueueStoreWork(target => target.SaveAsync(saved));
    }

    /// <summary>Runs store changes one at a time in call order, so a late save cannot bring back a cleared sign-up.
    /// Called under the lock.</summary>
    private void QueueStoreWork(Func<SavedRegistrationStore, Task> work)
    {
        if (store is null)
            return;

        var previous = _storeWork;
        _storeWork = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            try
            {
                await work(store).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                Trace.WriteLine($"[Registration] Saved sign-up not updated ({exception.GetType().Name}).");
            }
        });
    }
}
