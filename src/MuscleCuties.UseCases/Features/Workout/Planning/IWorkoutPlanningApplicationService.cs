using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

namespace MuscleCuties.UseCases.Features.Workout.Planning;

/// <summary>
/// Explicit application orchestration contract for workout planning.
/// Coordinates source loading, catalog retrieval, and proposal lifecycle while
/// delegating deterministic calculations inward to pure Core domain rules.
/// </summary>
public interface IWorkoutPlanningApplicationService
{
    Task<ReadyWorkoutPreview> PreviewReadyAsync(Guid userId, ReadyWorkoutRequest request, CancellationToken cancellationToken, bool supportsTimed = false);

    Task<StrengthPlanPreviewResponseV020> PreviewPlanAsync(
        Guid userId,
        StrengthPlanPreviewRequestV020 request,
        CancellationToken cancellationToken = default);

    Task<StrengthPlanProposalCreatedV020> CreateProposalAsync(
        Guid userId,
        StrengthPlanPreviewRequestV020 request,
        CancellationToken cancellationToken = default);

    Task<AcceptStrengthPlanProposalResultV020> AcceptProposalAsync(
        Guid userId,
        AcceptStrengthPlanProposalRequestV020 request,
        CancellationToken cancellationToken = default);

    Task<WorkoutPlanningCatalogResponse> GetCatalogAsync(
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Coordinates the planning use cases over the pure domain policies.
/// </summary>
public sealed class WorkoutPlanningApplicationService(
    PreviewStrengthPlanV020UseCase previewUseCase,
    CreateStrengthPlanProposalV020UseCase createProposalUseCase,
    AcceptStrengthPlanProposalV020UseCase acceptProposalUseCase,
    GetWorkoutPlanningCatalogUseCase catalogUseCase,
    PreviewReadyWorkoutUseCase readyUseCase,
    IPlanningClockPort? clockPort = null) : IWorkoutPlanningApplicationService
{
    private readonly IPlanningClockPort _clockPort = clockPort ?? new SystemPlanningClockPort();

    public Task<ReadyWorkoutPreview> PreviewReadyAsync(Guid userId, ReadyWorkoutRequest request, CancellationToken cancellationToken, bool supportsTimed = false)
        => readyUseCase.ExecuteAsync(userId, request, cancellationToken, supportsTimed);

    /// <summary>Previews a strength plan for the user.</summary>
    public async Task<StrengthPlanPreviewResponseV020> PreviewPlanAsync(
        Guid userId,
        StrengthPlanPreviewRequestV020 request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Default local date from clock port if not explicitly set
        if (request.LocalDate == default)
        {
            request = request with { LocalDate = _clockPort.GetCurrentLocalDate() };
        }

        return GenerationPlanV2Mapper.ForCanonicalUse(
            await previewUseCase.ExecuteAsync(userId, request, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Creates a proposal from the preview.</summary>
    public Task<StrengthPlanProposalCreatedV020> CreateProposalAsync(
        Guid userId,
        StrengthPlanPreviewRequestV020 request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.LocalDate == default)
        {
            request = request with { LocalDate = _clockPort.GetCurrentLocalDate() };
        }

        return createProposalUseCase.ExecuteAsync(userId, request, cancellationToken);
    }

    /// <summary>Accepts a proposal and applies the plan.</summary>
    public Task<AcceptStrengthPlanProposalResultV020> AcceptProposalAsync(
        Guid userId,
        AcceptStrengthPlanProposalRequestV020 request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return acceptProposalUseCase.ExecuteAsync(userId, request, cancellationToken);
    }

    /// <summary>The planning catalog.</summary>
    public Task<WorkoutPlanningCatalogResponse> GetCatalogAsync(
        CancellationToken cancellationToken = default)
    {
        return catalogUseCase.ExecuteAsync(cancellationToken);
    }
}
