using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;
using MuscleCuties.UI.Services.Profile;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay;

namespace MuscleCuties.UI.Services.Dashboard;

/// <summary>The reason for the last published phase state. It never carries a phase name or health detail.</summary>
public enum AdaptivePhaseOutcome
{
    Unresolved,
    Resolved,
    Hidden,
    Unknown,
    Stale,
    Ambiguous,
    Unavailable,
    ReadFailure,
    StorageError
}

/// <summary>Resolves the signed-in account's current phase for today from the existing cycle overview. It starts
/// neutral and private, never derives a phase from a browsed date or projects one, and publishes only after
/// rechecking account, local date, visibility and request generation.</summary>
public sealed class AdaptivePhaseContext(
    ICurrentProfileUserIdProvider userIdProvider,
    ICycleOverviewUseCase cycleOverview,
    PhaseVisibilityStore visibilityStore,
    Func<DateTime>? localToday = null)
{
    private readonly Func<DateTime> _localToday = localToday ?? (() => DateTime.Today);
    private readonly object _stateLock = new();
    // A pending or failed preference must override a stale visible value on foreground refresh.
    private readonly Dictionary<int, PreferenceWrite> _privateWrites = new();
    private sealed class PreferenceWrite
    {
        public bool Failed { get; set; }
    }

    private int _accountId;
    private int _generation;
    private CyclePhase _currentPhase = CyclePhase.Unknown;
    private bool _isHidden = true;
    private int _currentCycleDay;
    private int _cycleLength;
    private bool _preferenceWriteFailed;
    private bool _isRestored;
    private AdaptivePhaseOutcome _outcome = AdaptivePhaseOutcome.Unresolved;

    /// <summary>Raised on the caller's synchronization context after a published state change.</summary>
    public event EventHandler? Changed;

    /// <summary>The resolved phase, or Unknown when hidden, stale, unavailable, unknown or unresolved.</summary>
    public CyclePhase CurrentPhase
    {
        get { lock (_stateLock) return _currentPhase; }
    }

    /// <summary>True while the account preference, unresolved identity or a storage error keeps phase private.</summary>
    public bool IsHidden
    {
        get { lock (_stateLock) return _isHidden; }
    }

    /// <summary>Today's cycle day, or zero whenever the phase is hidden or unknown.</summary>
    public int CurrentCycleDay
    {
        get { lock (_stateLock) return _currentCycleDay; }
    }

    /// <summary>The predicted cycle length behind <see cref="CurrentCycleDay" />, or zero.</summary>
    public int CycleLength
    {
        get { lock (_stateLock) return _cycleLength; }
    }

    /// <summary>True for one of the four known phases.</summary>
    public bool HasKnownPhase => CurrentPhase is CyclePhase.Menstrual or CyclePhase.Follicular
        or CyclePhase.Ovulatory or CyclePhase.Luteal;

    /// <summary>True when the last hide/unhide write failed; the message carries no phase detail.</summary>
    public bool PreferenceWriteFailed
    {
        get { lock (_stateLock) return _preferenceWriteFailed; }
    }

    /// <summary>Why the last resolution ended as it did.</summary>
    public AdaptivePhaseOutcome Outcome
    {
        get { lock (_stateLock) return _outcome; }
    }

    /// <summary>Clears to neutral and private at once and discards every request already in flight.</summary>
    public void Invalidate()
    {
        bool changed;
        lock (_stateLock)
        {
            Interlocked.Increment(ref _generation);
            changed = _currentPhase != CyclePhase.Unknown || !_isHidden || _preferenceWriteFailed ||
                      _outcome != AdaptivePhaseOutcome.Unresolved;
            _currentPhase = CyclePhase.Unknown;
            _isHidden = true;
            _currentCycleDay = _cycleLength = 0;
            _accountId = 0;
            _isRestored = false;
            _preferenceWriteFailed = false;
            _outcome = AdaptivePhaseOutcome.Unresolved;
        }

        if (changed)
            RaiseChanged();
    }

    /// <summary>Publishes today's phase from the copy saved on this phone, so the first frame already has its colours and
    /// artwork. It follows the same rules as a live answer: visible preference first, and only a copy that proves a
    /// phase for today. Anything else leaves the neutral state.</summary>
    public async Task RestoreAsync(Func<CancellationToken, Task<CycleOverviewSnapshot?>> readCopy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(readCopy);
        var generation = Volatile.Read(ref _generation);
        var today = _localToday().Date;
        var userId = await ReadUserIdAsync(cancellationToken).ConfigureAwait(false);
        if (userId <= 0 ||
            await visibilityStore.ReadAsync(userId, cancellationToken).ConfigureAwait(false) != PhaseVisibilityState.Visible)
            return;

        var copy = await readCopy(cancellationToken).ConfigureAwait(false);
        var phase = ResolvePhase(copy, today);
        if (phase == CyclePhase.Unknown)
            return;
        lock (_stateLock)
        {
            if (generation != _generation || _privateWrites.ContainsKey(userId))
                return;
            _accountId = userId;
            _isRestored = true;
        }

        Publish(generation, userId, today, phase, hidden: false, AdaptivePhaseOutcome.Resolved, copy!.Prediction);
    }

    /// <summary>Starts neutral, then resolves today's phase for the current account. Any failure stays neutral. A phase
    /// restored a moment ago stays on screen until the live answer replaces it.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        bool restored;
        lock (_stateLock)
        {
            restored = _isRestored;
            _isRestored = false;
            if (restored)
                Interlocked.Increment(ref _generation);
        }

        if (!restored)
            Invalidate();
        var generation = Volatile.Read(ref _generation);
        var today = _localToday().Date;
        var userId = await ReadUserIdAsync(cancellationToken).ConfigureAwait(false);
        if (userId <= 0)
            return;

        bool keepPrivate;
        lock (_stateLock)
        {
            if (generation != _generation || _localToday().Date != today)
                return;
            _accountId = userId;
            keepPrivate = _privateWrites.TryGetValue(userId, out var write);
            _preferenceWriteFailed = write?.Failed == true;
        }

        if (keepPrivate)
        {
            Publish(generation, userId, today, CyclePhase.Unknown, hidden: true, AdaptivePhaseOutcome.Hidden);
            return;
        }

        var visibility = await visibilityStore.ReadAsync(userId, cancellationToken).ConfigureAwait(false);
        if (generation != Volatile.Read(ref _generation) || _localToday().Date != today)
            return;

        if (visibility != PhaseVisibilityState.Visible)
        {
            Publish(generation, userId, today, CyclePhase.Unknown, hidden: true,
                visibility == PhaseVisibilityState.Hidden
                    ? AdaptivePhaseOutcome.Hidden
                    : AdaptivePhaseOutcome.StorageError);
            return;
        }

        CycleOverviewSnapshot? snapshot = null;
        var readFailed = false;
        try
        {
            snapshot = await cycleOverview.LoadAsync(today, today, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            readFailed = true;
        }

        if (generation != Volatile.Read(ref _generation) || _localToday().Date != today)
            return;
        // The restored phase was proven for today; an outage does not disprove it.
        if (readFailed && restored)
            return;

        var currentUserId = await ReadUserIdAsync(cancellationToken).ConfigureAwait(false);
        if (currentUserId != userId)
            return;

        var recheckVisibility = await visibilityStore.ReadAsync(userId, cancellationToken).ConfigureAwait(false);
        if (generation != Volatile.Read(ref _generation) || _localToday().Date != today)
            return;

        if (recheckVisibility != PhaseVisibilityState.Visible)
        {
            Publish(generation, userId, today, CyclePhase.Unknown, hidden: true,
                recheckVisibility == PhaseVisibilityState.Hidden
                    ? AdaptivePhaseOutcome.Hidden
                    : AdaptivePhaseOutcome.StorageError);
            return;
        }

        var phase = ResolvePhase(snapshot, today);
        var outcome = phase != CyclePhase.Unknown
            ? AdaptivePhaseOutcome.Resolved
            : readFailed
                ? AdaptivePhaseOutcome.ReadFailure
                : snapshot is null
                    ? AdaptivePhaseOutcome.Unavailable
                    : ClassifyUnknown(snapshot, today);

        Publish(generation, userId, today, phase, hidden: false, outcome,
            phase == CyclePhase.Unknown ? null : snapshot!.Prediction);
    }

    /// <summary>Hides or shows phase styling for the current account. The write is serialized with other writes;
    /// hiding clears synchronously. False means the write failed and is exposed without revealing a phase.</summary>
    public async Task<bool> SetHiddenAsync(bool hidden, CancellationToken cancellationToken = default)
    {
        // Bind the tap to the account that supplied the displayed state. An asynchronous lookup
        // here could delay hiding or apply the preference to the next account instead.
        int userId;
        var request = new PreferenceWrite();
        Task<bool> write;
        lock (_stateLock)
        {
            userId = _accountId;
            if (userId <= 0)
                return false;

            Interlocked.Increment(ref _generation);
            _currentPhase = CyclePhase.Unknown;
            _isHidden = true;
            _isRestored = false;
            _currentCycleDay = _cycleLength = 0;
            _outcome = AdaptivePhaseOutcome.Hidden;
            _preferenceWriteFailed = false;
            // The store serializes mutations. Only the last request may update the presentation.
            write = visibilityStore.WriteHiddenAsync(userId, hidden, cancellationToken);
            _privateWrites[userId] = request;
        }
        RaiseChanged();

        var saved = await write.ConfigureAwait(false);
        lock (_stateLock)
        {
            if (!_privateWrites.TryGetValue(userId, out var latest) || latest != request)
                return saved;
            if (saved)
                _privateWrites.Remove(userId);
            else
                request.Failed = true;
            if (_accountId != userId)
                return saved;

            _preferenceWriteFailed = !saved;
        }

        if (!saved)
            RaiseChanged();
        else if (!hidden)
            await RefreshAsync(cancellationToken).ConfigureAwait(false);

        return saved;
    }

    /// <summary>Resolves a snapshot only when it proves a current phase for today; else Unknown.</summary>
    public static CyclePhase ResolvePhase(CycleOverviewSnapshot? snapshot, DateTime localToday)
    {
        if (snapshot is null)
            return CyclePhase.Unknown;

        var prediction = snapshot.Prediction;
        if (prediction is null || !prediction.HasActiveCycle || prediction.CurrentDay <= 0)
            return CyclePhase.Unknown;

        if (prediction.CurrentCycleStartDate is not { } startDate || startDate.Date > localToday.Date)
            return CyclePhase.Unknown;

        if (prediction.CachedAsOfDate is { } cachedAsOf && cachedAsOf.Date != localToday.Date)
            return CyclePhase.Unknown;

        return prediction.CurrentPhase is CyclePhase.Menstrual or CyclePhase.Follicular
            or CyclePhase.Ovulatory or CyclePhase.Luteal
            ? prediction.CurrentPhase
            : CyclePhase.Unknown;
    }

    private static AdaptivePhaseOutcome ClassifyUnknown(CycleOverviewSnapshot snapshot, DateTime today)
    {
        var prediction = snapshot.Prediction;
        if (prediction is null || !prediction.HasActiveCycle || prediction.CurrentDay <= 0 ||
            prediction.CurrentCycleStartDate is not { } start || start.Date > today.Date)
            return AdaptivePhaseOutcome.Ambiguous;

        if (prediction.CachedAsOfDate is { } cachedAsOf && cachedAsOf.Date != today.Date)
            return AdaptivePhaseOutcome.Stale;

        return AdaptivePhaseOutcome.Unknown;
    }

    private async Task<int> ReadUserIdAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await userIdProvider.GetCurrentUserIdAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return 0;
        }
    }

    private void Publish(int generation, int userId, DateTime today, CyclePhase phase, bool hidden,
        AdaptivePhaseOutcome outcome, CyclePredictionSummary? prediction = null)
    {
        bool changed;
        lock (_stateLock)
        {
            if (generation != Volatile.Read(ref _generation))
                return;
            if (_localToday().Date != today)
                return;

            var day = hidden ? 0 : prediction?.CurrentDay ?? 0;
            var length = hidden ? 0 : prediction?.PredictedCycleLength ?? 0;
            changed = _currentPhase != phase || _isHidden != hidden || _outcome != outcome ||
                      _currentCycleDay != day || _cycleLength != length;
            _currentCycleDay = day;
            _cycleLength = length;
            _currentPhase = hidden ? CyclePhase.Unknown : phase;
            _isHidden = hidden;
            _outcome = outcome;
        }

        if (changed)
            RaiseChanged();
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
