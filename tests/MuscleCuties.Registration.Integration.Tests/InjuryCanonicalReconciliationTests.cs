using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.CheckInAndInjury;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.UseCases.Features.CheckInAndInjury;
using MuscleCuties.UseCases.Features.Profile.WorkoutPreferences;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;
using Npgsql;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

public sealed class InjuryCanonicalReconciliationTests
{
    private const string ConnectionVariable = "MC_REGISTRATION_WRITE_TEST_POSTGRES";
    private const int StrengthMinutes = 60;
    private const int WarmupMinutes = 5;
    private const int CooldownMinutes = 5;
    private const int SyntheticHeight = 170;
    private const int SyntheticWeight = 64;
    private const int CycleLength = 28;
    private const int WorkoutDays = 3;
    private const int SecondWorkoutDayOffset = 2;
    private const int ThirdWorkoutDayOffset = 4;
    private const int PainLevel = 2;
    private const int CompletePercent = 100;
    private const int CompletedSets = 2;
    private const int CompletedRepetitions = 8;
    private const int UsernameSuffixLength = 10;
    private static readonly DateOnly BirthDate = new(1990, 1, 1);

    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClearanceRestoresThePlanAndAChangedReviewKeepsOnlyThatExerciseUnavailable(bool catalogChanged)
    {
        var connection = Environment.GetEnvironmentVariable(ConnectionVariable);
        Assert.False(string.IsNullOrWhiteSpace(connection));
        var parsed = new NpgsqlConnectionStringBuilder(connection);
        Assert.Equal("127.0.0.1", parsed.Host);
        Assert.StartsWith("mc_test_", parsed.Database, StringComparison.Ordinal);
        await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options);
        var user = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        var selectedDays = new[] { (int)today.DayOfWeek, (int)today.AddDays(SecondWorkoutDayOffset).DayOfWeek, (int)today.AddDays(ThirdWorkoutDayOffset).DayOfWeek };
        var strength = (int)WorkoutActivityType.GeneralStrength;
        var draft = new WorkoutPreferencesDto([strength], selectedDays,
            new Dictionary<int, int> { [strength] = StrengthMinutes }, "FullGym");
        int? changedExercise = null;
        string? originalEvidence = null;
        await SyntheticTenantSession.SetAsync(db, user);
        try
        {
            await using (var transaction = await db.Database.BeginTransactionAsync())
            {
                db.Users.Add(new UserRecord
                {
                    Id = user,
                    Email = $"injury-canonical-{user:N}@example.invalid",
                    Username = $"ic_{user.ToString("N")[..UsernameSuffixLength]}",
                    CredentialType = "Password",
                    PasswordHash = "synthetic-hash",
                    CreatedAt = now,
                    UpdatedAt = now,
                    IsOnboardingComplete = true
                });
                db.UserProfiles.Add(new UserProfileRecord
                {
                    Id = Guid.NewGuid(),
                    UserId = user,
                    Name = "Synthetic",
                    DateOfBirth = BirthDate,
                    Height = SyntheticHeight,
                    Weight = SyntheticWeight,
                    Goal = "MuscleTone",
                    WeightGoalPace = "Maintain",
                    TrainingExperienceLevel = "Beginner",
                    WorkoutDaysPerWeek = WorkoutDays,
                    CycleLength = CycleLength,
                    EquipmentLevel = "FullGym",
                    ConcurrencyVersion = 1,
                    UpdatedAt = now,
                    PreferredWorkoutActivityTypes = "GeneralStrength",
                    AvailableWorkoutWeekdaysJson = JsonSerializer.Serialize(selectedDays),
                    ActivitySessionDurationsJson = JsonSerializer.Serialize(new Dictionary<string, int> { ["GeneralStrength"] = StrengthMinutes }),
                    RequestedActivitySessionsPerWeekJson = "{}",
                    ExcludedStrengthExerciseIdsJson = "[]"
                });
                db.WorkoutAccountPlanningStates.Add(new WorkoutAccountPlanningStateRecord
                {
                    Id = Guid.NewGuid(),
                    UserId = user,
                    TimeZoneId = TimeZoneInfo.Utc.Id,
                    BaselineExperience = TrainingExperienceLevel.Beginner,
                    EffectiveExperience = TrainingExperienceLevel.Beginner
                });
                await db.SaveChangesAsync();
                var request = new StrengthPlanPreviewRequestV020(WorkoutActivityDto.GeneralStrength, today, null,
                    WarmupMinutes: WarmupMinutes, CooldownMinutes: CooldownMinutes)
                { DraftPreferences = draft };
                var source = await new PostgresStrengthPlanPreviewSourceV020(db).LoadInCurrentTransactionAsync(user, CancellationToken.None);
                var preview = PreviewStrengthPlanV020UseCase.EvaluateLoadedSource(user, request, source);
                Assert.True(preview.Status == "Feasible", JsonSerializer.Serialize(preview));
                Assert.Contains(preview.Sessions.SelectMany(session => session.Slots), slot => slot.ExerciseId.HasValue);
                await transaction.CommitAsync();
                var proposal = await new PostgresStrengthPlanProposalStoreV020(db).SaveAsync(user, request, preview, CancellationToken.None);
                var lease = Assert.IsType<PlanningLeaseDto>(proposal.Lease);
                var command = new AcceptStrengthPlanProposalRequestV020(proposal.ProposalId, lease.LeaseId, lease.Fence,
                    proposal.ProposalVersion, ReplacementConfirmed: true, ReducedVolumeAcknowledged: true);
                var store = new PostgresAcceptStrengthPlanProposalStoreV020(db);
                var accepted = await store.AcceptAsync(user, command, CancellationToken.None);
                Assert.True(accepted.Status == "Accepted", JsonSerializer.Serialize(accepted));
                Assert.Equal(accepted, await store.AcceptAsync(user, command, CancellationToken.None));
                var revision = await db.WorkoutPlanRevisionsV02.AsNoTracking().SingleAsync(row => row.UserId == user);
                Assert.Equal(accepted.RevisionId, revision.Id);
                Assert.Equal(proposal.ProposalId, revision.SourceProposalId);
            }
            var initialPlan = await db.WorkoutPlans.AsNoTracking().SingleAsync(row => row.UserId == user && row.IsActive);
            var prescribed = await db.WorkoutDayExercises.AsNoTracking().Where(row => row.UserId == user).ToListAsync();
            var prescribedIds = prescribed.Select(row => row.ExerciseId).ToHashSet();
            var restricted = (await db.WorkoutExerciseDefinitions.AsNoTracking().ToListAsync())
                .First(row => prescribedIds.Contains(row.Id) && row.Contraindications != InjuryFlag.None);
            var site = Enum.GetValues<InjuryFlag>().First(flag => flag != InjuryFlag.None &&
                (restricted.Contraindications & flag) == flag && ((int)flag & ((int)flag - 1)) == 0);
            var revisionsBeforeInjury = await db.WorkoutPlanRevisionsV02.AsNoTracking().CountAsync(row => row.UserId == user);
            var injuryStore = new PostgresCheckInAndInjuryStore(db, TimeProvider.System);
            var injuryId = Guid.NewGuid();
            var injury = new SaveInjuryObservationRequest(user, injuryId, (int)site, "Acute", today, PainLevel, today);
            await injuryStore.SaveInjuryAsync(injury, CancellationToken.None);
            var outcome = await new PostgresWorkoutPlanReconciler(db).ReconcileAsync(user);
            // A recorded active injury replaces affected exercises without a separate review gate.
            Assert.Equal(WorkoutReconciliationOutcome.Completed, outcome);
            var suppressedDays = await db.WorkoutDays.AsNoTracking()
                .Where(row => row.UserId == user && row.WorkoutPlanId == initialPlan.Id).ToListAsync();
            Assert.DoesNotContain(suppressedDays, day => day.IsRemovedBySafety);
            var episode = await db.WorkoutInjuryEpisodes.AsNoTracking().SingleAsync(row => row.UserId == user);
            Assert.Equal(injuryId, episode.InjuryLogId);
            var captured = await db.Set<WorkoutInjuryPrescriptionRecord>().AsNoTracking()
                .Where(row => row.UserId == user).ToListAsync();
            Assert.NotEmpty(captured);
            var prescribedById = prescribed.ToDictionary(row => row.Id);
            Assert.All(captured.Where(item => prescribedById.ContainsKey(item.OriginalWorkoutDayExerciseId)), item =>
            {
                Assert.Equal(episode.Id, item.EpisodeId);
                var original = prescribedById[item.OriginalWorkoutDayExerciseId];
                Assert.Equal((original.ExerciseId, original.Sets, original.Reps),
                    (item.OriginalExerciseId, item.OriginalSets, item.OriginalReps));
            });
            // An injury no longer replaces the accepted plan: the affected exercises are handled per exercise.
            var injuryPlan = await db.WorkoutPlans.AsNoTracking().SingleAsync(row => row.UserId == user && row.IsActive);
            Assert.Equal(initialPlan.Id, injuryPlan.Id);
            Assert.Equal(revisionsBeforeInjury, await db.WorkoutPlanRevisionsV02.AsNoTracking().CountAsync(row => row.UserId == user));
            var omittedSlots = await db.Set<WorkoutInjuryOmittedSlotRecord>().AsNoTracking()
                .Where(row => row.UserId == user).ToListAsync();
            Assert.Empty(omittedSlots);
            var replacementLinks = await db.WorkoutInjuryPrescriptionLinks.AsNoTracking()
                .Where(row => row.UserId == user).ToListAsync();
            var injuryDayIds = await db.WorkoutDays.AsNoTracking()
                .Where(day => day.UserId == user && day.WorkoutPlanId == injuryPlan.Id)
                .Select(day => day.Id).ToArrayAsync();
            var injuryExercises = await db.WorkoutDayExercises.AsNoTracking()
                .Where(row => row.UserId == user && injuryDayIds.Contains(row.WorkoutDayId)).ToListAsync();
            var injuryLinks = replacementLinks.Where(link =>
                injuryExercises.Any(row => row.Id == link.WorkoutDayExerciseId)).ToArray();
            Assert.All(replacementLinks, link => Assert.Equal(episode.Id, link.InjuryEpisodeId));
            await injuryStore.SaveInjuryAsync(injury with { Status = "Cleared" }, CancellationToken.None);
            if (catalogChanged)
            {
                changedExercise = restricted.Id;
                originalEvidence = restricted.ReviewEvidenceV020Json;
                var changedEvidence = JsonNode.Parse(originalEvidence!)!;
                changedEvidence["exercise"]!["conditionsAndExclusions"] = "Synthetic changed review condition; requires fresh confirmation.";
                var changedJson = changedEvidence.ToJsonString();
                await db.WorkoutExerciseDefinitions.Where(row => row.Id == restricted.Id)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.ReviewEvidenceV020Json, changedJson));
            }
            // Owner rule: a changed review condition holds back that one exercise, never the plan.
            Assert.Equal(WorkoutReconciliationOutcome.Completed,
                await new PostgresWorkoutPlanReconciler(db).ReconcileAsync(user));
            var clearedPlan = await db.WorkoutPlans.AsNoTracking().SingleAsync(row => row.UserId == user && row.IsActive);
            Assert.Equal(initialPlan.Id, clearedPlan.Id);
            Assert.Equal(revisionsBeforeInjury,
                await db.WorkoutPlanRevisionsV02.AsNoTracking().CountAsync(row => row.UserId == user));
            // Clearance links every affected prescription back to the pre-injury dose. Reinstating
            // the original exercise is proven only when the canonical plan selects it again;
            // otherwise the reviewed alternative stays optional and work stays pending.
            var hasConservativeRestoration = false;
            if (!catalogChanged && (injuryLinks.Length > 0 || omittedSlots.Count > 0))
            {
                var clearedDayIds = await db.WorkoutDays.AsNoTracking()
                    .Where(day => day.UserId == user && day.WorkoutPlanId == clearedPlan.Id)
                    .Select(day => day.Id).ToArrayAsync();
                var clearedExercises = await db.WorkoutDayExercises.AsNoTracking()
                    .Where(row => row.UserId == user && clearedDayIds.Contains(row.WorkoutDayId)).ToListAsync();
                var restoredOriginals = injuryLinks.Select(link => link.OriginalExerciseId)
                    .Concat(omittedSlots.Select(slot => slot.OriginalExerciseId)).ToHashSet();
                var restored = clearedExercises.Where(row => row.InjuryOriginalExerciseId is { } originalExerciseId &&
                    restoredOriginals.Contains(originalExerciseId)).ToArray();
                Assert.NotEmpty(restored);
                hasConservativeRestoration = restored.Any(row => row.ExerciseId != row.InjuryOriginalExerciseId);
                Assert.All(restored.Where(row => row.ExerciseId != row.InjuryOriginalExerciseId),
                    row => Assert.True(row.IsOptional));
                var restoredIds = restored.Select(row => row.Id).ToArray();
                var clearedSnapshots = await db.Set<WorkoutInjuryPrescriptionRecord>().AsNoTracking()
                    .Where(row => row.UserId == user && restoredIds.Contains(row.OriginalWorkoutDayExerciseId)).ToListAsync();
                var doseByOriginal = captured.Where(item => prescribedById.ContainsKey(item.OriginalWorkoutDayExerciseId))
                    .GroupBy(item => item.OriginalExerciseId)
                    .ToDictionary(group => group.Key, group => (group.First().OriginalSets, group.First().OriginalReps));
                Assert.All(restored, row =>
                {
                    Assert.True(doseByOriginal.TryGetValue(row.InjuryOriginalExerciseId!.Value, out var dose));
                    Assert.Contains(clearedSnapshots, snapshot =>
                        snapshot.OriginalWorkoutDayExerciseId == row.Id &&
                        snapshot.OriginalExerciseId == row.InjuryOriginalExerciseId &&
                        (snapshot.OriginalSets, snapshot.OriginalReps) == dose);
                });
                Assert.All(restored.Where(row => row.InjuryRestorationRequiredFromDate is not null), row =>
                    Assert.Equal(today.AddDays(WorkoutInjuryClearanceRule.OptionalCalendarDaysIncludingClearance),
                        row.InjuryRestorationRequiredFromDate));
            }
            var originalIds = prescribed.Select(item => item.Id).ToHashSet();
            var unchanged = await db.WorkoutDayExercises.AsNoTracking()
                .Where(row => row.UserId == user && originalIds.Contains(row.Id)).ToListAsync();
            Assert.Equal(prescribed.OrderBy(row => row.Id).Select(row => (row.Id, row.ExerciseId, row.Sets, row.Reps)),
                unchanged.OrderBy(row => row.Id).Select(row => (row.Id, row.ExerciseId, row.Sets, row.Reps)));
            var sessions = new PostgresWorkoutPlanAndSessionStore(db);
            var strengthDays = await db.WorkoutDays.AsNoTracking().Where(day => day.UserId == user &&
                day.WorkoutPlanId == clearedPlan.Id && day.WorkoutType == "Strength").Select(day => day.Id).ToArrayAsync();
            var strengthRows = prescribed.Where(row => strengthDays.Contains(row.WorkoutDayId)).ToArray();
            Assert.Contains(strengthRows, row => row.ExerciseId == restricted.Id);
            foreach (var day in strengthRows.GroupBy(row => row.WorkoutDayId))
            {
                var shown = await sessions.GetDetailAsync(user, PostgresWorkoutPlanAndSessionStore.ToStableWorkoutIntId(day.Key), CancellationToken.None);
                await SyntheticTenantSession.SetAsync(db, user);
                Assert.Equal(day.Where(row => !catalogChanged || row.ExerciseId != restricted.Id).Select(row => row.Id).Count(),
                    shown.Exercises.Count);
                Assert.Equal(!catalogChanged && day.Any(row => row.ExerciseId == restricted.Id),
                    shown.Exercises.Any(item => item.Name == restricted.Name));
            }
            // Exact restoration releases the pending flag; a conservative or deferred one keeps it.
            Assert.Equal(hasConservativeRestoration,
                (await db.WorkoutAccountPlanningStates.AsNoTracking().SingleAsync(row => row.UserId == user)).SafetyRegenerationPending);
        }
        finally
        {
            db.ChangeTracker.Clear();
            if (changedExercise is { } id)
                await db.WorkoutExerciseDefinitions.Where(row => row.Id == id)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.ReviewEvidenceV020Json, originalEvidence));
            await db.Users.Where(row => row.Id == user).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task BeginnerWithoutAcknowledgmentGetsFeasibleWeekAndHistoryIsPreserved()
    {
        var connection = Environment.GetEnvironmentVariable(ConnectionVariable);
        Assert.False(string.IsNullOrWhiteSpace(connection));
        var parsed = new NpgsqlConnectionStringBuilder(connection);
        Assert.Equal("127.0.0.1", parsed.Host);
        Assert.StartsWith("mc_test_", parsed.Database, StringComparison.Ordinal);
        await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options);
        var user = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        var selectedDays = new[] { (int)today.DayOfWeek, (int)today.AddDays(SecondWorkoutDayOffset).DayOfWeek, (int)today.AddDays(ThirdWorkoutDayOffset).DayOfWeek };
        var strength = (int)WorkoutActivityType.GeneralStrength;
        var draft = new WorkoutPreferencesDto([strength], selectedDays,
            new Dictionary<int, int> { [strength] = StrengthMinutes }, "FullGym");
        await SyntheticTenantSession.SetAsync(db, user);
        try
        {
            await using (var transaction = await db.Database.BeginTransactionAsync())
            {
                db.Users.Add(new UserRecord
                {
                    Id = user,
                    Email = $"injury-canonical-{user:N}@example.invalid",
                    Username = $"ic_{user.ToString("N")[..UsernameSuffixLength]}",
                    CredentialType = "Password",
                    PasswordHash = "synthetic-hash",
                    CreatedAt = now,
                    UpdatedAt = now,
                    IsOnboardingComplete = true
                });
                db.UserProfiles.Add(new UserProfileRecord
                {
                    Id = Guid.NewGuid(),
                    UserId = user,
                    Name = "Synthetic",
                    DateOfBirth = BirthDate,
                    Height = SyntheticHeight,
                    Weight = SyntheticWeight,
                    Goal = "MuscleTone",
                    WeightGoalPace = "Maintain",
                    TrainingExperienceLevel = "Beginner",
                    WorkoutDaysPerWeek = WorkoutDays,
                    CycleLength = CycleLength,
                    EquipmentLevel = "FullGym",
                    ConcurrencyVersion = 1,
                    UpdatedAt = now,
                    PreferredWorkoutActivityTypes = "GeneralStrength",
                    AvailableWorkoutWeekdaysJson = JsonSerializer.Serialize(selectedDays),
                    ActivitySessionDurationsJson = JsonSerializer.Serialize(new Dictionary<string, int> { ["GeneralStrength"] = StrengthMinutes }),
                    RequestedActivitySessionsPerWeekJson = "{}",
                    ExcludedStrengthExerciseIdsJson = "[]"
                });
                db.WorkoutAccountPlanningStates.Add(new WorkoutAccountPlanningStateRecord
                {
                    Id = Guid.NewGuid(),
                    UserId = user,
                    TimeZoneId = TimeZoneInfo.Utc.Id,
                    BaselineExperience = TrainingExperienceLevel.Beginner,
                    EffectiveExperience = TrainingExperienceLevel.Beginner
                });
                await db.SaveChangesAsync();
                var request = new StrengthPlanPreviewRequestV020(WorkoutActivityDto.GeneralStrength, today, null,
                    WarmupMinutes: WarmupMinutes, CooldownMinutes: CooldownMinutes)
                { DraftPreferences = draft };
                var source = await new PostgresStrengthPlanPreviewSourceV020(db).LoadInCurrentTransactionAsync(user, CancellationToken.None);
                var preview = PreviewStrengthPlanV020UseCase.EvaluateLoadedSource(user, request, source);
                // Reviewed coaching text is guidance, not a per-exercise acknowledgment, so a valid
                // beginner profile gets a feasible week with real strength content.
                Assert.True(preview.Status == "Feasible", JsonSerializer.Serialize(preview));
                Assert.Contains(preview.Sessions.SelectMany(session => session.Slots), slot => slot.ExerciseId.HasValue);
                await transaction.CommitAsync();
            }
            db.ChangeTracker.Clear();
            Assert.False(await db.WorkoutPlans.AsNoTracking().AnyAsync(row => row.UserId == user));
            Assert.False(await db.WorkoutPlanProposalsV02.AsNoTracking().AnyAsync(row => row.UserId == user));

            // A legacy plan without a verified revision can still have completed history. Injury
            // handling must suppress future work and retain that history while review is pending.
            var definition = (await db.WorkoutExerciseDefinitions.AsNoTracking().ToListAsync())
                .First(row => row.Contraindications != InjuryFlag.None);
            var flags = definition.Contraindications;
            var site = Enum.GetValues<InjuryFlag>().First(flag => flag != InjuryFlag.None && (flags & flag) == flag &&
                ((int)flag & ((int)flag - 1)) == 0);
            var planId = Guid.NewGuid();
            var futureDay = Guid.NewGuid();
            db.WorkoutPlans.Add(new WorkoutPlanRecord
            {
                Id = planId,
                UserId = user,
                Name = "Synthetic legacy plan",
                IsActive = true,
                CyclePhaseTarget = "Follicular",
                CreatedAt = now
            });
            db.WorkoutDays.Add(new WorkoutDayRecord
            {
                Id = futureDay,
                UserId = user,
                WorkoutPlanId = planId,
                Date = today.AddDays(2),
                DayOfWeek = (int)today.AddDays(SecondWorkoutDayOffset).DayOfWeek,
                WorkoutType = nameof(WorkoutType.Strength),
                Name = "Synthetic future strength"
            });
            db.WorkoutDayExercises.Add(new WorkoutDayExerciseRecord
            {
                Id = Guid.NewGuid(),
                UserId = user,
                WorkoutDayId = futureDay,
                ExerciseId = definition.Id,
                Sets = CompletedSets,
                Reps = CompletedRepetitions
            });
            var completedDay = Guid.NewGuid();
            var logId = Guid.NewGuid();
            var completedExerciseId = Guid.NewGuid();
            var exerciseLogId = Guid.NewGuid();
            db.WorkoutDays.Add(new WorkoutDayRecord
            {
                Id = completedDay,
                UserId = user,
                WorkoutPlanId = planId,
                Date = today.AddDays(-1),
                DayOfWeek = (int)today.AddDays(-1).DayOfWeek,
                WorkoutType = nameof(WorkoutType.Strength),
                Name = "Synthetic completed"
            });
            db.WorkoutLogs.Add(new WorkoutLogRecord
            {
                Id = logId,
                UserId = user,
                WorkoutDayId = completedDay,
                Date = today.AddDays(-1),
                CompletionPercent = CompletePercent,
                CreatedAt = now
            });
            db.WorkoutDayExercises.Add(new WorkoutDayExerciseRecord
            {
                Id = completedExerciseId,
                UserId = user,
                WorkoutDayId = completedDay,
                ExerciseId = definition.Id,
                Sets = CompletedSets,
                Reps = CompletedRepetitions
            });
            db.WorkoutExerciseLogs.Add(new WorkoutExerciseLogRecord
            {
                Id = exerciseLogId,
                UserId = user,
                WorkoutLogId = logId,
                WorkoutDayExerciseId = completedExerciseId,
                ExerciseId = definition.Id,
                CompletedSets = CompletedSets,
                CompletedReps = CompletedRepetitions,
                CreatedAt = now
            });
            await db.SaveChangesAsync();
            var injuryId = Guid.NewGuid();
            var injuryStore = new PostgresCheckInAndInjuryStore(db, TimeProvider.System);
            var injury = new SaveInjuryObservationRequest(user, injuryId, (int)site, "Acute", today, PainLevel, today);
            await injuryStore.SaveInjuryAsync(injury, CancellationToken.None);
            Assert.False((await db.WorkoutDays.AsNoTracking().SingleAsync(row => row.Id == futureDay)).IsRemovedBySafety);
            Assert.False((await db.WorkoutAccountPlanningStates.AsNoTracking().SingleAsync(row => row.UserId == user)).SafetyRegenerationPending);
            Assert.Equal(WorkoutReconciliationOutcome.Completed, await new PostgresWorkoutPlanReconciler(db).ReconcileAsync(user));
            await AssertHistoryAndPlanPreservedAsync();
            await injuryStore.SaveInjuryAsync(injury with { Status = "Cleared" }, CancellationToken.None);
            Assert.Equal(WorkoutReconciliationOutcome.Completed, await new PostgresWorkoutPlanReconciler(db).ReconcileAsync(user));
            Assert.NotNull((await db.WorkoutInjuryLogs.AsNoTracking().SingleAsync(row => row.Id == injuryId)).ClearedDate);
            await AssertHistoryAndPlanPreservedAsync();

            async Task AssertHistoryAndPlanPreservedAsync()
            {
                Assert.True(await db.WorkoutLogs.AsNoTracking().AnyAsync(row => row.Id == logId && row.UserId == user));
                Assert.True(await db.WorkoutExerciseLogs.AsNoTracking().AnyAsync(row => row.Id == exerciseLogId &&
                    row.CompletedSets == CompletedSets && row.CompletedReps == CompletedRepetitions));
                Assert.Equal(planId, (await db.WorkoutPlans.AsNoTracking().SingleAsync(row => row.UserId == user && row.IsActive)).Id);
                Assert.False(await db.WorkoutPlanRevisionsV02.AsNoTracking().AnyAsync(row => row.UserId == user));
                Assert.False(await db.Set<WorkoutInjuryOmittedSlotRecord>().AsNoTracking().AnyAsync(row => row.UserId == user));
                Assert.False((await db.WorkoutAccountPlanningStates.AsNoTracking().SingleAsync(row => row.UserId == user)).SafetyRegenerationPending);
            }
        }
        finally { db.ChangeTracker.Clear(); await db.Users.Where(row => row.Id == user).ExecuteDeleteAsync(); }
    }
}
