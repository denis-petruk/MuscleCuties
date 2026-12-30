using MuscleCuties.UseCases.Features.Workout.Injury;
using MuscleCuties.UseCases.Features.Workout.Planning;

namespace MuscleCuties.UI.Models.UI.Workout;

/// <summary>
/// The last-known advisories on the Train tab: the injury banner and the strength style offer. Stored with the overview
/// copy so both are on screen at the first paint instead of popping in after it. Plain data only.
/// </summary>
public sealed record WorkoutAdvisoryCopy(WorkoutInjuryImpactDto? Injury, StrengthStyleOfferDto? StyleOffer);
