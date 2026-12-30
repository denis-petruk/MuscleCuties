using MuscleCuties.Core.Domain.Workout.Planning;
using Xunit;
using S = MuscleCuties.Core.Domain.Workout.Planning.OccurrenceProjectionStatus;

namespace MuscleCuties.Core.Tests;

// Every expected number below is worked by hand from the published constants, not echoed from the rule.
public sealed class OccurrencePrescriptionRuleTests
{
    private static readonly OccurrenceKey Key = new(Guid.Parse("00000000-0000-0000-0000-0000000000a1"),
        Guid.Parse("00000000-0000-0000-0000-0000000000d1"), Guid.Parse("00000000-0000-0000-0000-0000000000b1"),
        Guid.Parse("00000000-0000-0000-0000-0000000000c1"));
    private static readonly OccurrencePrescriptionSlot Squat = new(0, "a-squat", 10, 10, 1, 3, 8, 12, 2, 90, 20m, "Prescribed");
    private static readonly OccurrencePrescriptionSlot Row = new(0, "b-row", 20, 20, 0, 2, 10, 10, null, 60, null, "Unknown", Unilateral: true);
    private static readonly OccurrenceFacts Clear = new(false, false, false, false, new HashSet<int>());

    private static OccurrenceBaseline Baseline(OccurrenceKey? key = null, int cardio = 0, int walk = 600,
        params OccurrencePrescriptionSlot[] slots) =>
        new(key ?? Key, slots.Length == 0 ? [Squat, Row] : slots, cardio, walk, "catalog-1");

    private static OccurrenceProposal Propose(OccurrenceRequest request, OccurrenceBaseline? baseline = null,
        OccurrenceFacts? facts = null, OccurrenceActiveEdit? edit = null) =>
        OccurrencePrescriptionRule.Propose(baseline ?? Baseline(), facts ?? Clear, edit, request);

    [Fact]
    public void ComponentSecondsMatchTheHandWorkedOccurrence()
    {
        var seconds = OccurrencePrescriptionRule.Project(Baseline(), Clear, null).EffectiveSeconds!;
        // setup 2x30; warm-up 1x45; work 3x10x4 + 2x10x4x2; rest 2x90 + 1x60; one transition; 10% of 685.
        Assert.Equal(new OccurrenceComponentSeconds(60, 60, 45, 280, 240, 60, 120, 68.5m, 0, 600), seconds);
        Assert.Equal(933.5m, seconds.Capped);
        Assert.Equal(1533.5m, seconds.Total);
    }

    [Theory]
    [InlineData(934, S.NoChange, 3, 2)]
    [InlineData(933, S.Available, 2, 2)]
    [InlineData(791, S.Available, 2, 2)]
    [InlineData(790, S.Available, 2, 1)]
    [InlineData(494, S.Available, 1, 1)]
    [InlineData(493, S.DoesNotFit, 3, 2)]
    public void ShorterFitsTheRequestedCapToTheSecond(int cap, S status, int squatSets, int rowSets)
    {
        var proposal = Propose(new(OccurrenceIntent.Shorter, cap));
        Assert.Equal(status, proposal.Status);
        var slots = status == S.Available ? proposal.After : proposal.Before;
        Assert.Equal([squatSets, rowSets], slots.Select(s => s.WorkingSets));
        if (status != S.Available)
        {
            Assert.Empty(proposal.After);
            Assert.Null(proposal.ProposalFingerprint);
            return;
        }
        Assert.True(proposal.AfterSeconds!.Capped <= cap);
        Assert.Equal(933.5m, proposal.BeforeSeconds!.Capped);
        // 2 squat sets: work 240, rest 150, uncertainty 55.5 -> 790.5; adding the row cut gives 636.5.
        var expected = (squatSets, rowSets) switch { (2, 2) => 790.5m, (2, 1) => 636.5m, _ => 493.5m };
        Assert.Equal(expected, proposal.AfterSeconds.Capped);
        Assert.Equal(RollingPlanReason.ShorterSession, proposal.ReasonCode);
    }

    [Fact]
    public void OptionalWalkIsCountedOnceOutsideTheCapAndMandatoryCardioInsideIt()
    {
        var withWalk = Propose(new(OccurrenceIntent.Shorter, 791), Baseline(walk: 1200));
        Assert.Equal(S.Available, withWalk.Status);
        Assert.Equal(1200m, withWalk.AfterSeconds!.OptionalWalking);
        Assert.Equal(withWalk.AfterSeconds.Capped + 1200m, withWalk.AfterSeconds.Total);
        Assert.Equal([2, 2], withWalk.After.Select(s => s.WorkingSets));

        // 300 s of mandatory cardio stays inside the cap: 493.5 + 300 is the floor with one set per slot.
        var withCardio = Propose(new(OccurrenceIntent.Shorter, 794), Baseline(cardio: 300, walk: 0));
        Assert.Equal(1233.5m, withCardio.BeforeSeconds!.Capped);
        Assert.Equal([1, 1], withCardio.After.Select(s => s.WorkingSets));
        Assert.Equal(793.5m, withCardio.AfterSeconds!.Capped);
        Assert.Equal(S.DoesNotFit, Propose(new(OccurrenceIntent.Shorter, 793), Baseline(cardio: 300)).Status);
    }

    [Fact]
    public void EasierChangesTheActualSafeDose()
    {
        var proposal = Propose(new(OccurrenceIntent.EasierVariation));
        Assert.Equal(S.Available, proposal.Status);
        Assert.Equal([Squat with { WorkingSets = 2, TargetRir = 3 }, Row with { WorkingSets = 1 }], proposal.After);
        Assert.True(proposal.AfterSeconds!.Capped < proposal.BeforeSeconds!.Capped);
        var single = Squat with { WorkingSets = 1 };
        Assert.Equal(S.NoChange, Propose(new(OccurrenceIntent.EasierVariation), Baseline(slots: single)).Status);
    }

    [Fact]
    public void SafeSwapUsesTheCandidatesOwnDoseAndNeverCopiesTheOriginalWeight()
    {
        var swapped = Propose(new(OccurrenceIntent.SafeSwap, PlanningSessionIndex: 0, SlotId: "a-squat",
            Swap: new(30, true, false, null, "CalibrationRequired")));
        Assert.Equal(S.Available, swapped.Status);
        var slot = swapped.After[0];
        Assert.Equal((10, 30, null, "CalibrationRequired", 3, 8, 12, 2, 90),
            (slot.SourceExerciseId, slot.ExerciseId, slot.LoadKg, slot.LoadStatus, slot.WorkingSets, slot.MinReps,
                slot.MaxReps, slot.TargetRir, slot.RestSeconds));
        Assert.Equal(Row, swapped.After[1]);
        Assert.Equal(8m, Propose(new(OccurrenceIntent.SafeSwap, PlanningSessionIndex: 0, SlotId: "b-row",
            Swap: new(31, true, false, 8m, "Prescribed"))).After[1].LoadKg);

        OccurrenceProposal Try(OccurrenceSwapOption? option, string slotId = "a-squat", OccurrenceFacts? facts = null) =>
            Propose(new(OccurrenceIntent.SafeSwap, PlanningSessionIndex: 0, SlotId: slotId, Swap: option), facts: facts);
        Assert.Equal(S.Deprecated, Try(new(30, true, true, null, "Unknown")).Status);
        Assert.Equal(S.Unsafe, Try(new(30, false, false, null, "Unknown")).Status);
        Assert.Equal(S.Unsafe, Try(new(30, true, false, null, "Unknown"),
            facts: Clear with { BlockedExerciseIds = new HashSet<int> { 30 } }).Status);
        Assert.Equal(S.NoChange, Try(new(10, true, false, null, "Unknown")).Status);
        Assert.Equal(S.Missing, Try(null).Status);
        Assert.Equal(S.Missing, Try(new(30, true, false, null, "Unknown"), "c-missing").Status);
        Assert.Equal(S.Missing, Propose(new(OccurrenceIntent.SafeSwap, PlanningSessionIndex: 1, SlotId: "a-squat",
            Swap: new(30, true, false, null, "Unknown"))).Status);
    }

    [Fact]
    public void TheSameExerciseInTwoSlotsIsSwappedOnlyInTheKeyedSlot()
    {
        var twin = Squat with { PlanningSessionIndex = 1, SlotId = "a-squat" };
        var proposal = Propose(new(OccurrenceIntent.SafeSwap, PlanningSessionIndex: 1, SlotId: "a-squat",
            Swap: new(30, true, false, null, "Unknown")), Baseline(slots: [Squat, twin]));
        Assert.Equal(S.Available, proposal.Status);
        Assert.Equal([10, 30], proposal.After.Select(s => s.ExerciseId));
    }

    [Fact]
    public void ShuffledRowsGiveTheSameProjectionAndProposal()
    {
        var request = new OccurrenceRequest(OccurrenceIntent.Shorter, 790);
        var ordered = Propose(request, Baseline(slots: [Squat, Row]));
        var shuffled = Propose(request, Baseline(slots: [Row, Squat]));
        Assert.Equal(ordered.ProposalFingerprint, shuffled.ProposalFingerprint);
        Assert.Equal(ordered.EffectiveStamp, shuffled.EffectiveStamp);
        Assert.Equal(ordered.After, shuffled.After);
        Assert.Matches("^[0-9a-f]{64}$", ordered.ProposalFingerprint!);
    }

    [Fact]
    public void AnAmbiguousStableKeyOrInvalidBaselineIsATypedUnavailability()
    {
        var duplicate = Row with { SlotId = "a-squat" };
        var ambiguous = OccurrencePrescriptionRule.Project(Baseline(slots: [Squat, duplicate]), Clear, null);
        Assert.Equal((S.Ambiguous, RollingPlanReason.OccurrenceAmbiguous), (ambiguous.Status, ambiguous.ReasonCode));
        Assert.Empty(ambiguous.Effective);
        Assert.Null(ambiguous.EffectiveStamp);
        Assert.Equal(S.Ambiguous, Propose(new(OccurrenceIntent.EasierVariation), Baseline(slots: [Squat, duplicate])).Status);
        Assert.Equal(S.Missing, OccurrencePrescriptionRule.Project(Baseline(slots: Squat with { WorkingSets = 0 }), Clear, null).Status);
        Assert.Equal(S.Missing, OccurrencePrescriptionRule.Project(Baseline(Key with { RevisionId = Guid.Empty }), Clear, null).Status);
    }

    [Fact]
    public void AnotherDayWeekPlanOrOwnerNeverSharesAStampOrProposal()
    {
        var request = new OccurrenceRequest(OccurrenceIntent.EasierVariation);
        var tokens = new[]
        {
            Key, Key with { DayId = Guid.NewGuid() }, Key with { PlanId = Guid.NewGuid() },
            Key with { RevisionId = Guid.NewGuid() }, Key with { OwnerId = Guid.NewGuid() }
        }.Select(key => Propose(request, Baseline(key))).ToArray();
        Assert.All(tokens, t => Assert.Equal(S.Available, t.Status));
        Assert.Equal(5, tokens.Select(t => t.ProposalFingerprint).Distinct().Count());
        Assert.Equal(5, tokens.Select(t => t.EffectiveStamp).Distinct().Count());
        Assert.All(tokens, t => Assert.Equal(tokens[0].After, t.After));
    }

    [Fact]
    public void TheProposalIsBoundToIntentAndToEquipmentOrFactChanges()
    {
        var shorter = Propose(new(OccurrenceIntent.Shorter, 900));
        var easier = Propose(new(OccurrenceIntent.EasierVariation));
        Assert.NotEqual(shorter.ProposalFingerprint, easier.ProposalFingerprint);
        Assert.Equal(shorter.EffectiveStamp, easier.EffectiveStamp);
        var otherFacts = Propose(new(OccurrenceIntent.Shorter, 900),
            facts: Clear with { BlockedExerciseIds = new HashSet<int> { 99 } });
        Assert.NotEqual(shorter.ProposalFingerprint, otherFacts.ProposalFingerprint);
        var legal = Propose(new(OccurrenceIntent.SafeSwap, PlanningSessionIndex: 0, SlotId: "a-squat",
            Swap: new(30, true, false, null, "Unknown")));
        var reloaded = Propose(new(OccurrenceIntent.SafeSwap, PlanningSessionIndex: 0, SlotId: "a-squat",
            Swap: new(30, true, false, 5m, "Prescribed")));
        Assert.NotEqual(legal.ProposalFingerprint, reloaded.ProposalFingerprint);
    }

    [Fact]
    public void BlockingFactsRefuseEveryIntentWithoutAProposal()
    {
        foreach (var (facts, status) in new (OccurrenceFacts, S)[]
                 {
                     (Clear with { IsStale = true }, S.Stale),
                     (Clear with { RequiresSafetyReview = true }, S.Unsafe),
                     (Clear with { HasRedFlag = true }, S.Unsafe),
                     (Clear with { IsStarted = true }, S.Started),
                     (Clear with { BlockedExerciseIds = new HashSet<int> { 20 } }, S.Unsafe)
                 })
        foreach (var intent in Enum.GetValues<OccurrenceIntent>())
        {
            var proposal = Propose(new(intent, 790, 0, "a-squat", new(30, true, false, null, "Unknown")), facts: facts);
            Assert.Equal(status, proposal.Status);
            Assert.Empty(proposal.After);
            Assert.Null(proposal.ProposalFingerprint);
        }
    }

    [Fact]
    public void TheActiveEditIsEffectiveTheTombstoneRestoresTheBaselineAndAForeignEditIsStale()
    {
        var baseline = OccurrencePrescriptionRule.Project(Baseline(), Clear, null);
        var after = new[] { Squat with { WorkingSets = 2 }, Row };
        var id = Guid.NewGuid();
        var active = OccurrencePrescriptionRule.Project(Baseline(), Clear,
            new(id, 1, baseline.BaselineFingerprint!, after, false));
        Assert.Equal((S.Available, id), (active.Status, active.ActiveAdjustmentId));
        Assert.Equal(after, active.Effective);
        Assert.Equal(baseline.Baseline, active.Baseline);
        Assert.Equal(790.5m, active.EffectiveSeconds!.Capped);
        Assert.NotEqual(baseline.EffectiveStamp, active.EffectiveStamp);
        Assert.Equal(S.AlreadyAdjusted, Propose(new(OccurrenceIntent.EasierVariation),
            edit: new(id, 1, baseline.BaselineFingerprint!, after, false)).Status);

        var tombstone = OccurrencePrescriptionRule.Project(Baseline(), Clear,
            new(id, 2, baseline.BaselineFingerprint!, after, true));
        Assert.Equal(baseline.Effective, tombstone.Effective);
        Assert.Null(tombstone.ActiveAdjustmentId);
        Assert.Equal(baseline.EffectiveStamp, tombstone.EffectiveStamp);

        var foreign = OccurrencePrescriptionRule.Project(Baseline(Key with { PlanId = Guid.NewGuid() }), Clear,
            new(id, 1, baseline.BaselineFingerprint!, after, false));
        Assert.Equal(S.Stale, foreign.Status);
        Assert.Empty(foreign.Effective);
    }
}
