using MuscleCuties.Infrastructure.ApiClient;
using MuscleCuties.UseCases.Features.Caching;

namespace MuscleCuties.UI.Services.Privacy;

/// <summary>
/// Lets a screen snapshot be read only for the account that holds the current session. The app has no app-level lock
/// today (the photo lock covers only private photos), so the answer is "the stored session belongs to this account".
/// A future app-level lock must make <see cref="IsUnlockedAsync"/> return false while it is up.
/// </summary>
public sealed class SnapshotAccessGate(IBackendSessionTokenStore sessionTokens) : ISnapshotAccessGate
{
    public async Task<bool> IsUnlockedAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        if (accountId == Guid.Empty)
            return false;

        var tokens = await sessionTokens.ReadTokensAsync(cancellationToken).ConfigureAwait(false);
        return tokens is not null && tokens.AccountId == accountId;
    }
}
