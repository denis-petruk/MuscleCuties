using MuscleCuties.Infrastructure.ApiClient;
using MuscleCuties.UseCases.Features.Workout.Planning;

namespace MuscleCuties.Infrastructure.Cloud;

/// <summary>The reviewed exercise-exclusion catalog through the backend, which is what a plan may exclude.</summary>
public sealed class CloudReviewedExerciseExclusionCatalogV020Store(
    IMuscleCutiesBackendApiClient apiClient) : IReviewedExerciseExclusionCatalogV020Store
{
    private const string CatalogRoute = "/api/v1/workouts/plan/exercise-exclusions";

    private Task<IReadOnlyList<ReviewedExerciseExclusionOptionV020>>? _catalog;

    /// <summary>The reviewed exclusions the backend offers. They are the same for every account, so one answer serves
    /// the whole run; a failed read is tried again.</summary>
    public Task<IReadOnlyList<ReviewedExerciseExclusionOptionV020>> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        if (_catalog is null or { IsFaulted: true } or { IsCanceled: true })
            _catalog = FetchAsync();
        return _catalog.WaitAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<ReviewedExerciseExclusionOptionV020>> FetchAsync()
    {
        var response = await apiClient.GetAsync<ReviewedExerciseExclusionOptionV020[]>(
            CatalogRoute,
            CancellationToken.None).ConfigureAwait(false);
        return CloudStoreResponse.RequireData(response, "reviewed exercise exclusion catalog");
    }
}
