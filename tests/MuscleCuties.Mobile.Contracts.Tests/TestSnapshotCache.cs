using MuscleCuties.UseCases.Features.Caching;

namespace MuscleCuties.Mobile.Contracts.Tests
{
    /// <summary>In-memory screen cache for tests: keyed by screen, day and version, with an account check.</summary>
    internal sealed class TestSnapshotCache : ILocalCacheService
    {
        private readonly Dictionary<ScreenSnapshotKey, (Guid Account, object Payload)> _screens = new();

        public int Saves { get; private set; }

        /// <summary>Raise it to imitate a wipe, which makes every running fetch stale.</summary>
        public long SnapshotGeneration { get; set; }

        /// <summary>Holds back the saves of the day plan, as a slow disk does.</summary>
        public TaskCompletionSource? PlanSaveGate { get; set; }
        public int WaitingPlanSaves { get; private set; }

        /// <summary>Stores a copy for a screen and day, as the screen itself would have saved it.</summary>
        public void SeedScreen(Guid accountId, string screen, DateOnly day, object payload) =>
            _screens[new ScreenSnapshotKey(screen, day, null, 1)] = (accountId, payload);

        public Task<CachedSnapshotEnvelope<T>?> LoadScreenSnapshotAsync<T>(Guid accountId, ScreenSnapshotKey key, CancellationToken cancellationToken = default) where T : class
        {
            foreach (var (stored, entry) in _screens)
            {
                if (stored.Screen != key.Screen || stored.LocalDate != key.LocalDate || stored.SchemaVersion != key.SchemaVersion)
                    continue;
                if (entry.Account != accountId)
                    break;
                var now = DateTimeOffset.UtcNow;
                return Task.FromResult<CachedSnapshotEnvelope<T>?>(new CachedSnapshotEnvelope<T>((T)entry.Payload, now, now.AddHours(12), 1));
            }
            return Task.FromResult<CachedSnapshotEnvelope<T>?>(null);
        }

        public async Task<bool> SaveScreenSnapshotAsync<T>(Guid accountId, ScreenSnapshotKey key, T payload, DateTimeOffset capturedAtUtc, long expectedGeneration, CancellationToken cancellationToken = default) where T : class
        {
            Saves++;
            _screens[key] = (accountId, payload);
            if (PlanSaveGate is { } gate && key.Screen.StartsWith("meal-plan", StringComparison.Ordinal))
            {
                WaitingPlanSaves++;
                await gate.Task;
            }
            return true;
        }

        public Task ActivateAccountAsync(Guid accountId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveActiveWorkoutSnapshotAsync(Guid accountId, ActiveWorkoutSessionSnapshot snapshot, DateTimeOffset capturedAtUtc, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CachedSnapshotEnvelope<ActiveWorkoutSessionSnapshot>?> LoadActiveWorkoutSnapshotAsync(Guid accountId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SaveCycleStateSnapshotAsync(Guid accountId, CycleStateSnapshot snapshot, DateTimeOffset capturedAtUtc, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CachedSnapshotEnvelope<CycleStateSnapshot>?> LoadCycleStateSnapshotAsync(Guid accountId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SaveNutritionTargetsSnapshotAsync(Guid accountId, DailyNutritionTargetsSnapshot snapshot, DateTimeOffset capturedAtUtc, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CachedSnapshotEnvelope<DailyNutritionTargetsSnapshot>?> LoadNutritionTargetsSnapshotAsync(Guid accountId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SaveRollingPlanSnapshotAsync(Guid accountId, RollingPlanCacheSnapshot snapshot, DateTimeOffset capturedAtUtc, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CachedSnapshotEnvelope<RollingPlanCacheSnapshot>?> LoadRollingPlanSnapshotAsync(Guid accountId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ClearAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
