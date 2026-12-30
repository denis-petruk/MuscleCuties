namespace MuscleCuties.UseCases.Features.Cycle.PhaseLog;

/// <summary>Removes a period start that was recorded by mistake; the flow and symptoms she logged stay.</summary>
public sealed class RemoveCycleStartUseCase(ICyclePhaseLogStore store)
{
    private static readonly DateOnly MinimumDate = new(1970, 1, 1);
    private static readonly DateOnly MaximumDate = new(2100, 12, 31);

    /// <summary>Removes the start on the local date for its owner.</summary>
    public Task<SaveCyclePhaseLogOutput> ExecuteAsync(Guid ownerId, DateOnly localDate,
        CancellationToken cancellationToken = default) =>
        ownerId == Guid.Empty || localDate < MinimumDate || localDate > MaximumDate
            ? Task.FromResult(new SaveCyclePhaseLogOutput(SaveCyclePhaseLogOutcomeKind.InvalidInput))
            : store.RemoveStartAsync(ownerId, localDate, cancellationToken);
}
