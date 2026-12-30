using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using Xunit;

namespace MuscleCuties.Server.Tests;

public sealed partial class RollingPlanEndpointTests
{
    [Theory]
    [InlineData("start")]
    [InlineData("ready/start")]
    public async Task OldStartReceiptIsNotAuthorityToReopen(string alias)
    {
        var receipt = new ReceiptStore();
        var (app, rolling, client, owner) = await StartAsync(sessions: receipt);
        await using var dispose = app;
        using var http = client;
        receipt.Owner = owner;
        var old = receipt.Frozen;
        var binding = receipt.Binding;
        var command = new StartWorkoutSessionCommand("original-start", Guid.NewGuid(), "Exercise",
            old.StartedAtUtc, PlannedWorkoutDayId: old.PlannedWorkoutDayId, ReadyBinding: binding);
        var path = "/api/v1/workouts/sessions/" + alias;
        // The original canonical session can differ from the proposed id. Do not redirect to another winner.
        Assert.NotEqual(old.SessionId, command.SessionId);
        foreach (var change in new[] { "closed", "cancelled", "missing", "sibling", "revision",
                     "version", "replaced", "occurrence", "day", "held", "live" })
        {
            receipt.Current = old with { ConfirmedActiveSeconds = 37, Replayed = false };
            receipt.CurrentBinding = binding;
            receipt.Held = change == "held";
            switch (change)
            {
                case "closed": receipt.Current = receipt.Current with { CompletedAtUtc = old.StartedAtUtc, IsCompleted = true }; break;
                case "cancelled": receipt.Current = receipt.Current with { IsCanceled = true }; break;
                case "missing": receipt.Current = null; break;
                case "sibling": receipt.Current = receipt.Current with { SessionId = Guid.NewGuid() }; break;
                case "revision": receipt.CurrentBinding = binding with { RevisionId = Guid.NewGuid() }; break;
                case "version": receipt.CurrentBinding = binding with { Version = binding.Version + 1 }; break;
                case "replaced": receipt.CurrentBinding = binding with { PlanId = Guid.NewGuid() }; break;
                case "occurrence": receipt.CurrentBinding = binding with { OccurrenceId = Guid.NewGuid() }; break;
                case "day": receipt.Current = receipt.Current with { PlannedWorkoutDayId = 3 }; break;
            }
            using var response = await http.PostAsJsonAsync(path, command);
            if (change == "live")
            {
                response.EnsureSuccessStatusCode();
                var current = (await response.Content.ReadFromJsonAsync<ActiveWorkoutSessionSnapshot>())!;
                Assert.True(current.Replayed);
                Assert.Equal(old.SessionId, current.SessionId);
                Assert.Equal(37, current.ConfirmedActiveSeconds);
            }
            else
            {
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                var result = await response.Content.ReadFromJsonAsync<JsonElement>();
                Assert.False(result.TryGetProperty("sessionId", out _));
            }
        }
        Assert.Equal(11, receipt.ReceiptReads);
        Assert.Equal(11, receipt.CurrentReads);
        Assert.Equal(0, rolling.Commits);
        Assert.Equal(0, old.ConfirmedActiveSeconds);
    }

    [Fact]
    public async Task ValidLegacyReplayCanReturnOnlyItsFrozenOccurrence()
    {
        var receipt = new ReceiptStore();
        var (app, rolling, client, owner) = await StartAsync(sessions: receipt);
        await using var dispose = app;
        using var http = client;
        receipt.Owner = owner;
        receipt.Current = receipt.Frozen with { Replayed = false, ConfirmedActiveSeconds = 13 };
        receipt.CurrentBinding = receipt.Binding;
        var command = new StartWorkoutSessionCommand("original-start", Guid.NewGuid(), "Exercise",
            receipt.Frozen.StartedAtUtc, PlannedWorkoutDayId: receipt.Frozen.PlannedWorkoutDayId);
        const string path = "/api/v1/workouts/sessions/start";
        using var live = await http.PostAsJsonAsync(path, command);
        live.EnsureSuccessStatusCode();
        Assert.Equal(13, (await live.Content.ReadFromJsonAsync<ActiveWorkoutSessionSnapshot>())!.ConfirmedActiveSeconds);
        receipt.CurrentBinding = receipt.Binding with { OccurrenceId = Guid.NewGuid() };
        using var sibling = await http.PostAsJsonAsync(path, command);
        Assert.Equal(HttpStatusCode.Conflict, sibling.StatusCode);
        Assert.Equal(2, receipt.CurrentReads);
        Assert.Equal(2, receipt.ReceiptReads);
        Assert.Equal(0, rolling.Commits);
    }

    private sealed class ReceiptStore : IWorkoutActiveSessionStore
    {
        internal readonly ReadySessionBinding Binding = new(Guid.NewGuid(), Guid.NewGuid(), 2, Guid.NewGuid());
        internal readonly ActiveWorkoutSessionSnapshot Frozen;
        internal ReceiptStore() => Frozen = new(Guid.NewGuid(), "Fictional", DateTime.UtcNow, null, 0, 0, null, null,
            false, false, [], true, 17) { OccurrenceId = Binding.OccurrenceId };
        internal Guid Owner;
        internal bool Held;
        internal int ReceiptReads, CurrentReads;
        internal ActiveWorkoutSessionSnapshot? Current;
        internal ReadySessionBinding? CurrentBinding;
        public Task<ActiveWorkoutSessionSnapshot> StartSessionAsync(Guid userId, StartWorkoutSessionCommand command, CancellationToken ct)
        {
            Assert.Equal(Owner, userId);
            Assert.Equal("original-start", command.IdempotencyKey);
            ReceiptReads++;
            return Task.FromResult(Frozen);
        }
        public Task<(ActiveWorkoutSessionSnapshot? Current, ReadySessionBinding? Binding, bool Held)> ReadStartReplayAsync(
            Guid userId, Guid sessionId, CancellationToken ct)
        {
            Assert.Equal(Owner, userId);
            Assert.Equal(Frozen.SessionId, sessionId);
            CurrentReads++;
            return Task.FromResult((Current, CurrentBinding, Held));
        }
        public Task<IReadOnlyList<PlannedWorkoutSessionHistoryEntry>> GetPlannedSessionHistoryAsync(Guid u, int day, CancellationToken ct) => throw new NotSupportedException();
        public Task<ActiveWorkoutSessionSnapshot?> GetPlannedSessionAsync(Guid u, int day, CancellationToken ct) => throw new NotSupportedException();
        public Task<ActiveWorkoutSessionSnapshot?> GetSessionAsync(Guid u, Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<ActiveWorkoutSessionSnapshot?> UpsertSetAsync(Guid u, UpsertWorkoutSessionSetCommand c, CancellationToken ct) => throw new NotSupportedException();
        public Task<ActiveWorkoutSessionSnapshot?> FinishSessionAsync(Guid u, FinishWorkoutSessionCommand c, CancellationToken ct) => throw new NotSupportedException();
        public Task<ActiveWorkoutSessionSnapshot?> CancelSessionAsync(Guid u, CancelWorkoutSessionCommand c, CancellationToken ct) => throw new NotSupportedException();
        public Task<ActiveWorkoutSessionSnapshot?> ResumeTimingAsync(Guid u, ResumeWorkoutTimingCommand c, CancellationToken ct) => throw new NotSupportedException();
        public Task<ActiveWorkoutSessionSnapshot?> CheckpointTimingAsync(Guid u, CheckpointWorkoutTimingCommand c, CancellationToken ct) => throw new NotSupportedException();
    }
}
