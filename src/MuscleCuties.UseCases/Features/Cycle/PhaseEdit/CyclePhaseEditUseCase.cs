using MuscleCuties.Core.Domain.Cycle;
using MuscleCuties.UseCases.Features.Cycle.Contracts;

namespace MuscleCuties.UseCases.Features.Cycle.PhaseEdit;

/// <summary>Applies a correction, refusing one that would put phases out of order.</summary>
public sealed class CyclePhaseEditUseCase(ICyclePhaseEditStore store) : ICyclePhaseEditUseCase
{
    /// <summary>Applies the correction, refusing one that would leave the phases out of order.</summary>
    public Task<CyclePhaseEditResult> SaveAsync(CyclePhaseEditRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            CycleQuickLogRule.Validate(new CycleQuickLogInput(request.Date.Date,
                false, null, [], CycleContractMapper.ToCore(request.Phase), request.Note));
        }
        catch (ArgumentException)
        {
            return Task.FromResult(CyclePhaseEditResult.InvalidInput);
        }

        return store.SaveAsync(request with { Date = request.Date.Date }, cancellationToken);
    }

    /// <summary>Removes the period start on a day.</summary>
    public Task<CyclePhaseEditResult> RemoveStartAsync(DateTime date, CancellationToken cancellationToken = default) =>
        store.RemoveStartAsync(date.Date, cancellationToken);
}
