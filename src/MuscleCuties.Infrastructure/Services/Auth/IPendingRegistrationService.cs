using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.Core.Services.Auth;

/// <summary>A registration that is waiting for its code: the details typed and the challenge it must answer.</summary>
public sealed record PendingRegistrationData(
    string Email,
    string Username,
    string? Password,
    UserCredentialType CredentialType,
    string? AppleUserId = null,
    string? ChallengeId = null,
    string? VerificationToken = null,
    bool IsVerified = false,
    string? PrivacyNoticeVersion = null,
    DateTimeOffset? PrivacyConsentAcceptedAtUtc = null,
    DateTimeOffset? VerificationExpiresAtUtc = null);

/// <summary>The profile answers held while the code is being confirmed, so nothing is saved before the account exists.</summary>
public sealed record StagedProfileData(
    string Name,
    DateTime BirthDate,
    float Height,
    float Weight,
    string ProfileImagePath,
    int CycleLength,
    IReadOnlySet<WorkoutActivityType> SelectedActivities,
    bool UseMetricSystem = true);

/// <summary>Holds a registration between the form and the code that confirms it.</summary>
public interface IPendingRegistrationService
{
    bool HasPendingRegistration { get; }
    bool IsVerified { get; }
    PendingRegistrationData? CurrentRegistration { get; }
    StagedProfileData? StagedProfile { get; }

    PendingRegistrationData StartEmailRegistration(string email, string username, string password, string? challengeId,
        string? privacyNoticeVersion = null, DateTimeOffset? privacyConsentAcceptedAtUtc = null);
    void StartAppleRegistration(string appleUserId, string email, string username);
    void UpdateChallengeId(string challengeId);
    void ConfirmChallenge(string challengeId, string verificationToken);

    bool TryUpdateChallengeId(PendingRegistrationData expectedRegistration, string challengeId,
        out PendingRegistrationData? updatedRegistration);

    /// <summary>Confirms the challenge. With an expiry the sign-up is also kept on the device until then.</summary>
    bool TryConfirmChallenge(PendingRegistrationData expectedRegistration, string verificationToken,
        DateTimeOffset? verificationExpiresAtUtc = null);
    bool TryClear(PendingRegistrationData expectedRegistration);
    void StageProfile(StagedProfileData profile);
    bool TryStageProfile(PendingRegistrationData expectedRegistration, StagedProfileData profile);
    void Clear();

    /// <summary>The unfinished profile form of a verified email sign-up, in the form's own format.</summary>
    string? FormDraft { get; }

    /// <summary>Keeps the unfinished profile form; ignored unless a verified email sign-up is open.</summary>
    Task SaveFormDraftAsync(string draft);

    /// <summary>Reopens the sign-up kept on this device, or forgets it when its verification has expired.</summary>
    Task<RegistrationResume> ResumeAsync();

    /// <summary>True for a reopened sign-up: the device does not keep the password, so it is asked for again.</summary>
    bool NeedsPassword { get; }

    /// <summary>Takes the password for the open verified sign-up, in memory only.</summary>
    void SetPassword(string password);

    /// <summary>Forgets the open sign-up when its verification has run out and says whose it was.</summary>
    bool TryExpire(out string email);

    /// <summary>Completes when every change so far has reached the device storage.</summary>
    Task WhenSavedAsync();
}
