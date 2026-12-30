using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;

namespace MuscleCuties.UI.Models.UI.Nutrition;

/// <summary>The day overview the Nutrition screen shows, plus the health activity adjustment applied to its calorie
/// target. This is the encrypted snapshot payload for today, so it holds plain data only.</summary>
public sealed record NutritionDaySnapshot(NutritionOverviewResponse Overview, float ActivityAdjustment);
