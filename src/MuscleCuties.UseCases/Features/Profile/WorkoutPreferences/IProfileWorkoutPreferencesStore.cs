namespace MuscleCuties.UseCases.Features.Profile.WorkoutPreferences;

/// <summary>How a preferences save ended, so the page can say what actually happened.</summary>
public enum WorkoutPreferencesSaveOutcome
{
    /// <summary>Stored.</summary>
    Saved = 0,

    /// <summary>Refused because the plan moved on: an unsettled preview or a newer profile version.</summary>
    PlanConflict = 1,

    /// <summary>Refused because the request itself was not acceptable.</summary>
    Refused = 2,

    /// <summary>Not stored because the service could not be reached.</summary>
    Unavailable = 3
}

/// <summary>The workout preferences read and write.</summary>
public interface IProfileWorkoutPreferencesStore
{
    Task<WorkoutPreferencesDto?> LoadAsync(CancellationToken cancellationToken);

    Task<WorkoutPreferencesSaveOutcome> SaveAsync(WorkoutPreferencesDto preferences, CancellationToken cancellationToken);
}
