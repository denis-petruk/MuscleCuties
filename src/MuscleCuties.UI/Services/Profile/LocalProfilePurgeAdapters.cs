using MuscleCuties.Core.Services.Auth;
using MuscleCuties.Core.Services.Profile;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UseCases.Features.Profile.Overview;

namespace MuscleCuties.UI.Services.Profile;

/// <summary>Account deletion as the profile feature sees it: the purge service does the work, and the session</summary>
/// port supplies the identity.</summary>
public sealed class LocalProfileAccountDeletion(
    IAppAccountPurgeService purgeService,
    IProfileAccountSession session) : IProfileAccountDeletion
{
    /// <summary>Deletes the account's local data.</summary>
    public async Task<ProfileAccountDeletionResult> DeleteLocalAccountAsync(
        int userId,
        ConfirmedAccountDeletion confirmation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (userId <= 0 || await session.GetCurrentUserIdAsync(cancellationToken).ConfigureAwait(false) != userId)
            return new ProfileAccountDeletionResult(false,
                UiTextCatalog.Get("Profile_DeleteAccount_ConfirmAccountFailed"));

        var result = await purgeService.PurgeAccountDataAsync(userId, confirmation, cancellationToken)
            .ConfigureAwait(false);
        return new ProfileAccountDeletionResult(result.Succeeded,
            result.Errors.Count > 0 ? result.Errors[0] : null, result.ManualAppleRevocationRequired);
    }
}
