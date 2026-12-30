namespace MuscleCuties.UI.Services.Profile;

/// <summary>The protected local storage the visibility flag is kept in. Only the hide flag is stored per account.</summary>
public interface IProtectedPhaseVisibilityStorage
{
    Task<string?> GetAsync(string key, CancellationToken cancellationToken = default);
    Task SetAsync(string key, string value, CancellationToken cancellationToken = default);
    Task RemoveAsync(string key, CancellationToken cancellationToken = default);
}

/// <summary>What a visibility read found. Any storage failure stays private because it is unresolved.</summary>
public enum PhaseVisibilityState
{
    Visible,
    Hidden,
    Unresolved
}

/// <summary>Persists only the hide flag per stable account in protected local storage. A missing flag means
/// visible for a confirmed account; a read error stays unresolved so the caller keeps phase private.</summary>
public sealed class PhaseVisibilityStore(IProtectedPhaseVisibilityStorage storage)
{
    private const string KeyPrefix = "privacy.phase.hidden.";
    private const string HiddenValue = "1";
    private readonly object _writeLock = new();
    private Task<bool> _writeTail = Task.FromResult(true);

    /// <summary>The current visibility for an account, never revealing a phase on failure.</summary>
    public async Task<PhaseVisibilityState> ReadAsync(int userId, CancellationToken cancellationToken = default)
    {
        if (userId <= 0)
            return PhaseVisibilityState.Unresolved;

        try
        {
            var value = await storage.GetAsync(BuildKey(userId), cancellationToken).ConfigureAwait(false);
            return value switch
            {
                null or "" => PhaseVisibilityState.Visible,
                HiddenValue => PhaseVisibilityState.Hidden,
                _ => PhaseVisibilityState.Unresolved
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return PhaseVisibilityState.Unresolved;
        }
    }

    /// <summary>Writes the hide flag for one account. Writes are serialized; false means the write failed.</summary>
    public Task<bool> WriteHiddenAsync(int userId, bool hidden, CancellationToken cancellationToken = default)
    {
        if (userId <= 0)
            return Task.FromResult(false);

        lock (_writeLock)
        {
            var previous = _writeTail;
            _writeTail = RunWriteAsync(previous, userId, hidden, cancellationToken);
            return _writeTail;
        }
    }

    private async Task<bool> RunWriteAsync(Task<bool> previous, int userId, bool hidden,
        CancellationToken cancellationToken)
    {
        try
        {
            await previous.ConfigureAwait(false);
        }
        catch
        {
            // Keep the write chain alive after an earlier failure.
        }

        try
        {
            var key = BuildKey(userId);
            if (hidden)
                await storage.SetAsync(key, HiddenValue, cancellationToken).ConfigureAwait(false);
            else
                await storage.RemoveAsync(key, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static string BuildKey(int userId) => $"{KeyPrefix}{userId}";
}
