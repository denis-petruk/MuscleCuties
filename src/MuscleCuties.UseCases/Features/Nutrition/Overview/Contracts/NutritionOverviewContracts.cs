namespace MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;

/// <summary>A request for the nutrition overview of a day.</summary>
public sealed record NutritionOverviewRequest(
    DateOnly Date,
    string BreakfastPreference = "Savoury"
);

/// <summary>The day's macro targets.</summary>
public sealed record NutritionTargetMacrosDto(
    float Calories,
    float Protein,
    float Carbs,
    float Fats,
    NutritionMealDistributionDto? MealDistribution = null
);

/// <summary>How the day's calories split across meals.</summary>
public sealed record NutritionMealDistributionDto(float Breakfast, float Lunch, float Dinner, float Snack);

/// <summary>What has been eaten, against the targets.</summary>
public sealed record NutritionConsumedMacrosDto(
    float Calories,
    float Protein,
    float Carbs,
    float Fats
);

/// <summary>One macro's share of the day, with the amount it accounts for.</summary>
public sealed record MacroBreakdownItemDto(
    string Name,
    float Grams,
    float Calories,
    float Progress
);

/// <summary>One micronutrient's total for the day.</summary>
public sealed record DailyMicronutrientDto(
    string Group,
    string Name,
    string Unit,
    float Amount,
    float Goal
);

/// <summary>
/// Additive, backward-compatible coverage metadata. <see cref="Status"/> is one of KnownZero,
/// Complete, Partial or Unavailable. It states what the micronutrient totals actually cover; it
/// never changes an amount and is absent for clients that do not read it. <see cref="EstimatedNutrients"/> names the
/// nutrients whose day total includes a value estimated from a similar generic food.
/// </summary>
public sealed record MicronutrientCoverageDto(
    string Status,
    int CoveredItemCount,
    int UncoveredItemCount,
    IReadOnlyList<string> UnavailableItemNames,
    IReadOnlyList<string>? EstimatedNutrients = null
);

/// <summary>One meal's summary in the overview.</summary>
public sealed record MealSummaryDto(
    Guid HistoryId,
    int LoggedMealId,
    string Time,
    string MealType,
    string Name,
    string CaloriesText,
    string MacrosText,
    string FiberText,
    string NutrientSummaryText,
    float Calories,
    float Protein,
    float Carbs,
    float Fats,
    IReadOnlyList<MacroBreakdownItemDto> MacroItems,
    IReadOnlyList<DailyMicronutrientDto> Micronutrients,
    string IngredientSummary = ""
);

/// <summary>Ingredient amount in grams and nutrient densities per 100 grams.</summary>
public sealed record MealSuggestionComponentDto(
    int FoodItemId,
    string Name,
    string ComponentType,
    string Role,
    float Grams,
    bool IsLocked,
    float Calories,
    float Protein,
    float Carbs,
    float Fats,
    string NameRu = ""
);

/// <summary>One component of a suggested meal, with its ingredients.</summary>
public sealed record MealSuggestionComponentGroupDto(
    string ComponentType,
    string Title,
    IReadOnlyList<MealSuggestionComponentDto> Items
);

/// <summary>A meal the planner suggests, sized to the day's remaining targets.</summary>
public sealed record MealSuggestionDto(
    string ConceptName,
    string ConceptDescription,
    IReadOnlyList<string> SpiceBlendNames,
    IReadOnlyList<MealSuggestionComponentDto> Components,
    IReadOnlyList<MealSuggestionComponentGroupDto> ComponentGroups,
    float Calories,
    float Protein,
    float Carbs,
    float Fats,
    float Score,
    string Style,
    string IconGlyph,
    string DirectionsText,
    string RecipeId = "",
    int Minutes = 0,
    string ConceptNameRu = "",
    string ConceptDescriptionRu = "",
    IReadOnlyList<string>? SpiceBlendNamesRu = null,
    string DirectionsTextRu = "",
    IReadOnlyList<DailyMicronutrientDto>? Micronutrients = null,
    IReadOnlyList<MealSideDto>? Sides = null
);

/// <summary>A side that goes with a planned meal (fruit, bread, dairy, drink and similar), with its real catalog id.</summary>
public sealed record MealSideDto(
    string SideId,
    int FoodItemId,
    string Name,
    string NameRu,
    string Group,
    float Grams,
    string UnitHint,
    string UnitHintRu,
    float Calories,
    float Protein,
    float Carbs,
    float Fats,
    IReadOnlyList<DailyMicronutrientDto>? Micronutrients = null
);

/// <summary>A food and its grams in a meal on screen.</summary>
public sealed record PlannedPortionDto(int FoodItemId, float Grams);

/// <summary>A side and its grams in a meal on screen.</summary>
public sealed record PlannedSidePortionDto(string SideId, int FoodItemId, float Grams);

/// <summary>What another slot shows on screen, so a replacement is planned around it and not around the first plan.</summary>
public sealed record PlannedSlotDto(
    string MealType,
    string RecipeId,
    IReadOnlyList<PlannedPortionDto> Ingredients,
    IReadOnlyList<PlannedSidePortionDto>? Sides = null
);

/// <summary>
/// The plan as the client knows it, so the server fits the open meals around the diary without losing her choices.
/// </summary>
/// <param name="Picked">The dishes she chose instead of the first ones.</param>
/// <param name="Shown">The open slots as they are on screen.</param>
/// <param name="FirstDishes">The first plan these choices belong to, by slot. Choices for another plan are ignored.</param>
/// <param name="Refused">The dishes she refused, by slot.</param>
public sealed record DayPlanScreenDto(
    IReadOnlyList<PlannedSlotDto> Picked,
    IReadOnlyList<PlannedSlotDto> Shown,
    IReadOnlyDictionary<string, string> FirstDishes,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? Refused = null
);

/// <summary>What the diary holds for a slot, whether or not it was the planned dish.</summary>
public sealed record LoggedSlotDto(
    float Calories,
    float Protein,
    float Carbs,
    float Fats,
    IReadOnlyList<DailyMicronutrientDto> Micronutrients
);

/// <summary>
/// One planned meal in the day's plan. <see cref="RefusedRecipeIds"/> and <see cref="OtherMeals"/> are used only in a
/// refresh request: the dishes already refused for this slot, the one on screen last, and what the other slots show.
/// <see cref="Logged"/> is what the diary holds for the slot. A whole meal takes the slot; a small extra stands next to the
/// planned dish. The day's numbers count both. <see cref="FirstDish"/> names the dish of the day's first plan.
/// </summary>
public sealed record DayMealPlanItemDto(
    string MealType,
    float TargetCalories,
    float TargetProtein,
    float TargetCarbs,
    float TargetFats,
    float DailyCaloriesTarget,
    bool IsAlreadyLogged,
    MealSuggestionDto? Suggestion,
    string ErrorMessage = "",
    IReadOnlyList<DailyMicronutrientDto>? DayMicronutrients = null,
    float MinimumMicronutrientRatio = 0f,
    bool DayMeetsMicronutrientFloor = false,
    IReadOnlyList<string>? UnknownMicronutrientNames = null,
    IReadOnlyList<string>? RefusedRecipeIds = null,
    IReadOnlyList<PlannedSlotDto>? OtherMeals = null,
    LoggedSlotDto? Logged = null,
    string? FirstDish = null
);

/// <summary>An ingredient she is adding to a meal, with its weight.</summary>
public sealed record MealIngredientInputDto(
    int FoodItemId,
    string Name,
    float Grams,
    float Amount,
    string ServingLabel,
    float Calories,
    float Protein,
    float Carbs,
    float Fats,
    string SourceSummary
);

/// <summary>
/// A meal to log. With a <see cref="RequestId"/> the write is idempotent: the same id sent twice stores one meal, and the
/// id names that meal when it is removed.
/// </summary>
public sealed record LogMealRequest(
    DateOnly Date,
    string MealType,
    TimeSpan MealTime,
    IReadOnlyList<MealIngredientInputDto> Ingredients,
    string? AcceptedSuggestionName = null,
    string? AcceptedSuggestionPhase = null,
    Guid? RequestId = null
);

/// <summary>A change to a logged meal.</summary>
public sealed record UpdateMealRequest(
    int MealId,
    DateOnly Date,
    string MealType,
    TimeSpan MealTime,
    IReadOnlyList<MealIngredientInputDto> Ingredients
);

/// <summary>A food to create from inside the meal flow. The amounts are for the stated serving.</summary>
/// <param name="GtinUpc">The package's barcode, so the next scan finds this food.</param>
/// <param name="Source">The record kind of outside label data; null for values she typed.</param>
/// <param name="IsShared">True when everyone may find the food. A client that does not send it keeps the food private.</param>
public sealed record CreateCustomFoodRequest(
    string Name,
    float ServingAmount,
    string ServingUnit,
    float Calories,
    float Protein,
    float Carbs,
    float Fats,
    string? CompanySource = null,
    float? IronMilligrams = null,
    float? VitaminB12Micrograms = null,
    float? VitaminDMicrograms = null,
    float? CalciumMilligrams = null,
    string? GtinUpc = null,
    string? Source = null,
    float? FiberGrams = null,
    float? VitaminCMilligrams = null,
    float? VitaminAMicrograms = null,
    float? VitaminB6Milligrams = null,
    float? FolateMicrograms = null,
    float? MagnesiumMilligrams = null,
    float? ZincMilligrams = null,
    float? PotassiumMilligrams = null,
    bool IsShared = false
)
{
    /// <summary>True for the label data of a known outside source, which may hold a food without calories, such as water.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsLabelData => Source == Core.Domain.Nutrition.FoodCatalogProvenanceRule.OpenFoodFactsDataType;

    /// <summary>The extra nutrients, in the order the food record stores them.</summary>
    internal IEnumerable<float?> ExtraNutrients =>
        [FiberGrams, VitaminCMilligrams, VitaminAMicrograms, VitaminB6Milligrams, FolateMicrograms,
            MagnesiumMilligrams, ZincMilligrams, PotassiumMilligrams];
}

/// <summary>The created food, so the meal can reference it immediately.</summary>
/// <param name="IsShared">True when a copy of the food is in the shared catalog.</param>
/// <param name="SharingRefusal">Why a food she wanted to share stayed private, as a code from <c>SharedFoodRule</c>.</param>
public sealed record CustomFoodResultDto(
    int FoodItemId,
    string Name,
    float Calories,
    float Protein,
    float Carbs,
    float Fats,
    string SourceSummary,
    float? ServingSize,
    string? ServingSizeUnit,
    string? ServingOptionsJson,
    string NutritionSummary,
    bool IsShared = false,
    string? SharingRefusal = null
);

/// <summary>The targets broken down by source, so the client can explain where a number came from.</summary>
public sealed record NutritionTargetBreakdownDto(
    string Source,
    float? StartingEnergyCalories,
    float? GoalAdjustmentCalories,
    float? PhaseAdjustmentCalories,
    float? CalculatedCalories,
    float? SavedRequestedCalories,
    float ShownCalories,
    bool HasSavedMacroOverride,
    bool SavedRequestDiffersFromShownTarget
);

/// <summary>The whole overview payload for one day.</summary>
public sealed record NutritionOverviewResponse(
    NutritionTargetMacrosDto Targets,
    NutritionConsumedMacrosDto Consumed,
    string CurrentPhase,
    string CurrentPhaseName,
    string PhaseFocusTitle,
    string PhaseFocusCopy,
    IReadOnlyList<MealSummaryDto> Meals,
    IReadOnlyList<DailyMicronutrientDto> Micronutrients,
    string BreakfastPreference,
    string PhaseAvailability = "Available",
    string TargetSource = "Account targets",
    NutritionTargetBreakdownDto? TargetBreakdown = null,
    MicronutrientCoverageDto? MicronutrientCoverage = null,
    string? DietaryTags = null
);
