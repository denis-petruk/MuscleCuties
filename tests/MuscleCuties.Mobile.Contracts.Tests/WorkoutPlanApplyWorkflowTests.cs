using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Workout.Planning;

using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

public sealed class WorkoutPlanApplyWorkflowTests
{
    [Fact]
    public async Task Closing_preview_during_confirmation_does_not_renew_or_prepare_old_replacement()
    {
        var proposal = CreateProposal();
        var current = true;
        var renewals = 0;
        var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var pending = StrengthPlanGenerationDecisions.PrepareApplyAsync(proposal, fromApplyTap: true,
            replacementDisclosedUpFront: false, _ => confirmation.Task, () => "Replace active plan",
            _ =>
            {
                renewals++;
                return Task.FromResult(new PlanningLeaseResult("Granted", proposal.Lease));
            }, () => current);

        Assert.False(pending.IsCompleted);
        current = false;
        confirmation.SetResult(true);
        var result = await pending;

        Assert.Null(result.Request);
        Assert.False(result.InvalidLease);
        Assert.Equal(0, renewals);
    }

    [Theory]
    [InlineData("Granted")]
    [InlineData("Stale")]
    public async Task Closing_preview_during_lease_renewal_ignores_late_result(string leaseStatus)
    {
        var proposal = CreateProposal();
        var current = true;
        var renewal = new TaskCompletionSource<PlanningLeaseResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        var pending = StrengthPlanGenerationDecisions.PrepareApplyAsync(proposal, fromApplyTap: true,
            replacementDisclosedUpFront: true, null, () => "Replace active plan",
            _ => renewal.Task, () => current);

        Assert.False(pending.IsCompleted);
        current = false;
        renewal.SetResult(new PlanningLeaseResult(leaseStatus, proposal.Lease));
        var result = await pending;

        Assert.Null(result.Request);
        Assert.False(result.InvalidLease);
    }

    [Fact]
    public async Task Current_Apply_keeps_acknowledgment_and_uses_only_original_proposal_and_renewed_lease()
    {
        var proposal = CreateProposal();
        var renewed = new PlanningLeaseDto(Guid.NewGuid(), 6, DateTimeOffset.UnixEpoch.AddMinutes(2));

        var result = await StrengthPlanGenerationDecisions.PrepareApplyAsync(proposal, fromApplyTap: true,
            replacementDisclosedUpFront: true, null, () => "Replace active plan",
            request =>
            {
                Assert.Equal(proposal.ProposalId, request.ProposalId);
                Assert.Equal(proposal.Lease!.LeaseId, request.LeaseId);
                return Task.FromResult(new PlanningLeaseResult("Granted", renewed));
            }, () => true);

        var request = Assert.IsType<AcceptStrengthPlanProposalRequestV020>(result.Request);
        Assert.False(result.InvalidLease);
        Assert.Equal(proposal.ProposalId, request.ProposalId);
        Assert.Equal(renewed.LeaseId, request.LeaseId);
        Assert.Equal(renewed.Fence, request.Fence);
        Assert.True(request.ReplacementConfirmed);
        Assert.True(request.ReducedVolumeAcknowledged);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task Accept_client_is_called_only_for_the_still_current_apply(bool current, int expectedCalls)
    {
        var proposal = CreateProposal();
        var result = await StrengthPlanGenerationDecisions.PrepareApplyAsync(proposal, fromApplyTap: true,
            replacementDisclosedUpFront: true, null, () => "Replace active plan",
            _ => Task.FromResult(new PlanningLeaseResult("Granted", proposal.Lease)), () => true);
        var calls = 0;

        var dispatch = StrengthPlanGenerationDecisions.DispatchApplyIfCurrent(result.Request, () => current,
            request =>
            {
                calls++;
                Assert.Equal(proposal.ProposalId, request.ProposalId);
                return Task.FromResult(new AcceptStrengthPlanProposalResultV020("Accepted", Guid.NewGuid(), null, null));
            });

        Assert.Equal(expectedCalls, calls);
        if (current)
        {
            Assert.NotNull(dispatch);
            Assert.Equal("Accepted", (await dispatch).Status);
        }
        else
        {
            Assert.Null(dispatch);
        }
    }

    private static StrengthPlanProposalCreatedV020 CreateProposal() =>
        new(Guid.NewGuid(), new StrengthPlanPreviewResponseV020("synthetic", "1", "1", "Feasible",
            0, [], [], [], [], RequiresReducedVolumeAcknowledgment: true), true,
            new PlanningLeaseDto(Guid.NewGuid(), 5, DateTimeOffset.UnixEpoch.AddMinutes(1)),
            ProposalVersion: 3, ReplacesExistingPlan: true);
}
