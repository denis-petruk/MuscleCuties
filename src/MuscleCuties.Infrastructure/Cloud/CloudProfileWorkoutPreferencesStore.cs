

namespace MuscleCuties.Infrastructure.Cloud;

/// <summary>The workout preferences through the backend.</summary>
public sealed class CloudProfileWorkoutPreferencesStore(
    IMuscleCutiesBackendApiClient apiClient) : IProfileWorkoutPreferencesStore
{
    private const string ProfileRoute = "/api/v1/profile";
    private const string WorkoutPreferencesRoute = "/api/v1/profile/workout-preferences";

    /// <summary>The saved preferences, or nothing before they have been saved.</summary>
    public async Task<WorkoutPreferencesDto?> LoadAsync(CancellationToken cancellationToken)
    {
        var response = await apiClient.GetAsync<ServerProfileSnapshot>(ProfileRoute, cancellationToken).ConfigureAwait(false);
        if (response.Status == BackendApiStatus.NotFound)
            return null;
        var snapshot = CloudStoreResponse.RequireData(response, "workout preferences profile");
        return CloudWorkoutPreferencesSnapshotMapper.ToPreferences(snapshot);
    }

    /// <summary>Saves the preferences against the version that was read.</summary>
    public async Task<WorkoutPreferencesSaveOutcome> SaveAsync(WorkoutPreferencesDto preferences,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var currentResponse = await apiClient.GetAsync<ServerProfileSnapshot>(ProfileRoute, cancellationToken)
            .ConfigureAwait(false);
        if (currentResponse.Status != BackendApiStatus.Success || currentResponse.Data is null)
            return WorkoutPreferencesSaveOutcome.Unavailable;

        var response = await apiClient.SendMutationAsync<object, CloudProfileWriteResponse>(
            HttpMethod.Put,
            WorkoutPreferencesRoute,
            new
            {
                expectedVersion = currentResponse.Data.Version,
                activityTypes = preferences.ActivityTypes,
                availableWeekdays = preferences.AvailableWeekdays,
                activitySessionDurationsMinutes = preferences.ActivitySessionDurationsMinutes,
                equipmentLevel = preferences.EquipmentLevel ?? currentResponse.Data.EquipmentLevel,
                requestedSessionsPerWeek = preferences.RequestedSessionsPerWeek ?? new Dictionary<int, int>(),
                excludedExerciseIds = preferences.ExcludedExerciseIds?.ToArray() ?? [],
                gluteFocus = preferences.GluteFocus,
                equipmentCapabilities = (preferences.HasSliders is not null ||
                    preferences.HasConfirmedBandAnchor is not null ||
                    preferences.HasDumbbells is not null ||
                    preferences.HasBands is not null)
                    ? new
                    {
                        hasSliders = preferences.HasSliders,
                        hasConfirmedBandAnchor = preferences.HasConfirmedBandAnchor,
                        hasDumbbells = preferences.HasDumbbells,
                        hasBands = preferences.HasBands
                    }
                    : null
            },
            idempotencyKey: Guid.NewGuid().ToString("N"),
            cancellationToken).ConfigureAwait(false);
        // A refused write is not an outage: the plan moved on (an unsettled preview or a newer
        // version), so the page has to say that instead of asking the person to retry later.
        return response.Status switch
        {
            BackendApiStatus.Success => WorkoutPreferencesSaveOutcome.Saved,
            BackendApiStatus.Conflict => WorkoutPreferencesSaveOutcome.PlanConflict,
            BackendApiStatus.ValidationFailed => WorkoutPreferencesSaveOutcome.Refused,
            _ => WorkoutPreferencesSaveOutcome.Unavailable
        };
    }
}
