using System.Diagnostics;

namespace MuscleCuties.Infrastructure.ApiClient;

/// <summary>
/// Ends a session the server no longer accepts: finishes the sign-out cleanup and shows sign-in exactly once,
/// however many screens were refused at the same time.
/// </summary>
public sealed class SessionEndCoordinator : IDisposable
{
    private readonly object _gate = new();
    private readonly IBackendSessionLostSignal _signal;
    private readonly IBackendSessionTokenStore _tokenStore;
    private readonly Func<Task> _signOutAsync;
    private readonly Func<Task> _clearDeviceCopiesAsync;
    private readonly Func<string?, Task> _showSignInAsync;
    private Task? _ending;

    /// <summary>Takes the normal sign-out (used only while tokens are still stored), the cleanup of device copies the API
    /// client does not own, and the navigation to sign-in, which receives the email or username when it is known.</summary>
    public SessionEndCoordinator(
        IBackendSessionLostSignal signal,
        IBackendSessionTokenStore tokenStore,
        Func<Task> signOutAsync,
        Func<Task> clearDeviceCopiesAsync,
        Func<string?, Task> showSignInAsync)
    {
        _signal = signal;
        _tokenStore = tokenStore;
        _signOutAsync = signOutAsync;
        _clearDeviceCopiesAsync = clearDeviceCopiesAsync;
        _showSignInAsync = showSignInAsync;
        _signal.SessionLost += OnSessionLost;
    }

    /// <summary>Ends the current session and shows sign-in. A call while one is running joins it.</summary>
    public Task EndAsync()
    {
        lock (_gate)
        {
            if (_ending is { IsCompleted: false })
                return _ending;
            // The signal is raised inside the client's refresh lock, so the work must not start on that call.
            return _ending = Task.Run(EndCoreAsync);
        }
    }

    /// <summary>True while a session is stored. A screen that needs one must not open after it has gone.</summary>
    public async Task<bool> HasSessionAsync()
    {
        var tokens = await _tokenStore.ReadTokensAsync().ConfigureAwait(false);
        if (tokens is null || tokens.AccountId == Guid.Empty)
            return false;
        lock (_gate)
        {
            if (_ending is { IsCompleted: true })
                _ending = null;
        }
        return true;
    }

    /// <summary>Waits for the running or finished end of the last session; false when nothing has ended it.</summary>
    public async Task<bool> JoinEndingAsync()
    {
        Task? ending;
        lock (_gate)
            ending = _ending;
        if (ending is null)
            return false;
        await ending.ConfigureAwait(false);
        return true;
    }

    /// <summary>Stops listening for lost sessions.</summary>
    public void Dispose() => _signal.SessionLost -= OnSessionLost;

    private void OnSessionLost(object? sender, EventArgs e) => _ = EndAsync();

    private async Task EndCoreAsync()
    {
        var identifier = _signal.LostSignInIdentifier;
        try
        {
            var tokens = await _tokenStore.ReadTokensAsync().ConfigureAwait(false);
            if (tokens is not null)
            {
                identifier ??= tokens.SignInIdentifier;
                await _signOutAsync().ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[Session] Sign-out cleanup failed ({exception.GetType().Name}).");
        }

        try
        {
            await _clearDeviceCopiesAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[Session] Device copy cleanup failed ({exception.GetType().Name}).");
        }

        try
        {
            await _showSignInAsync(identifier).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[Session] Return to sign-in failed ({exception.GetType().Name}).");
        }
        finally
        {
            _signal.Acknowledge();
        }
    }
}
