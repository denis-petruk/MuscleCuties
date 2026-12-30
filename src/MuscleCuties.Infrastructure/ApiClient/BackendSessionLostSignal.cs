namespace MuscleCuties.Infrastructure.ApiClient;

/// <summary>
/// U-01: raised when the server rejects the refresh token and the client clears the session, so the
/// app shell can return the person to sign-in instead of leaving screens on synthetic 401s.
/// </summary>
public interface IBackendSessionLostSignal
{
    /// <summary>Raised once when a refresh is refused, not on every failed call afterwards.</summary>
    event EventHandler? SessionLost;

    /// <summary>The email or username the lost session was signed in with, when it is known.</summary>
    string? LostSignInIdentifier { get; }

    /// <summary>Raises <see cref="SessionLost"/> at most once until <see cref="Acknowledge"/>.</summary>
    void NotifySessionLost(string? signInIdentifier = null);

    /// <summary>The shell handled the loss (sign-in is showing); a later loss may be signalled again.</summary>
    void Acknowledge();

    /// <summary>Keeps a loss from being announced while the account is being deleted: refusals are then expected.</summary>
    void Hold();

    /// <summary>Ends <see cref="Hold"/>. A loss noticed meanwhile is dropped when the account is gone, and announced
    /// otherwise.</summary>
    void Release(bool accountDeleted);
}

/// <summary>Carries the one event that tells the app its session has gone, so every caller stops retrying with a token
/// that will not come back.</summary>
public sealed class BackendSessionLostSignal : IBackendSessionLostSignal
{
    private const int Idle = 0;
    private const int Raised = 1;
    private int _state = Idle;
    private readonly object _holdGate = new();
    private bool _held;
    private bool _missed;
    private string? _missedIdentifier;

    /// <summary>Raised once when a refresh is refused, not on every failed call afterwards.</summary>
    public event EventHandler? SessionLost;

    /// <summary>The email or username the lost session was signed in with, when it is known.</summary>
    public string? LostSignInIdentifier { get; private set; }

    /// <summary>Announces the loss to whoever is listening, at most once per signal.</summary>
    public void NotifySessionLost(string? signInIdentifier = null)
    {
        lock (_holdGate)
        {
            if (_held)
            {
                _missed = true;
                _missedIdentifier = signInIdentifier;
                return;
            }
        }
        if (Interlocked.Exchange(ref _state, Raised) != Idle)
            return;
        LostSignInIdentifier = signInIdentifier;
        SessionLost?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Clears the signal once the app has handled the lost session.</summary>
    public void Acknowledge()
    {
        LostSignInIdentifier = null;
        Interlocked.Exchange(ref _state, Idle);
    }

    /// <summary>Holds announcements back until <see cref="Release"/>.</summary>
    public void Hold()
    {
        lock (_holdGate)
            _held = true;
    }

    /// <summary>Resumes announcements, replaying a held one unless the account was deleted.</summary>
    public void Release(bool accountDeleted)
    {
        bool replay;
        string? identifier;
        lock (_holdGate)
        {
            replay = _missed && !accountDeleted;
            identifier = _missedIdentifier;
            _held = false;
            _missed = false;
            _missedIdentifier = null;
        }
        if (replay)
            NotifySessionLost(identifier);
    }
}
