using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;
using BarcodeModel = MuscleCuties.Core.Domain.Nutrition.Barcode;

namespace MuscleCuties.UseCases.Features.Nutrition.Overview;

/// <summary>What a personal food must hold before it is stored; the phone and the server ask the same question.</summary>
internal static class CustomFoodRequestRule
{
    private const int MaximumBarcodeLength = 40;

    /// <summary>True when the food has a name, a weighed serving, usable nutrients and, when scanned, a valid code.</summary>
    public static bool IsValid(CreateCustomFoodRequest request) =>
        (request.Source is null || request.IsLabelData) &&
        (request.GtinUpc is not { } code ||
         (BarcodeModel.Create(code) is { IsValid: true } barcode && barcode.NormalizedValue.Length <= MaximumBarcodeLength)) &&
        request.ExtraNutrients.All(value => value is null || (float.IsFinite(value.Value) && value.Value >= 0f)) &&
        CustomFoodCreationRule.IsValidRequest(
            request.Name,
            request.ServingAmount,
            request.ServingUnit,
            request.Calories,
            request.Protein,
            request.Carbs,
            request.Fats,
            request.IronMilligrams,
            request.VitaminB12Micrograms,
            request.VitaminDMicrograms,
            request.CalciumMilligrams,
            request.IsLabelData);
}
