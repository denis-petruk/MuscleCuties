using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.Barcode.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;
using BarcodeModel = MuscleCuties.Core.Domain.Nutrition.Barcode;

namespace MuscleCuties.UseCases.Features.Nutrition.Barcode;

/// <summary>
/// The phone's barcode lookup: our own catalog and her foods first, then the public product database. A product found
/// outside comes with its label; it becomes one of her foods only when she logs it.
/// </summary>
/// <param name="catalog">The lookup in our own catalog and her foods.</param>
/// <param name="source">The public product database.</param>
public sealed class PackagedFoodBarcodeLookup(
    ILookupBarcodeUseCase catalog,
    IPackagedFoodSource source) : ILookupBarcodeUseCase
{
    private const float ReferenceGrams = 100f;

    /// <summary>Finds the food behind a code, or what is known of it.</summary>
    public async Task<BarcodeLookupResult> ExecuteAsync(BarcodeLookupRequest request, CancellationToken cancellationToken = default)
    {
        BarcodeLookupResult? own = null;
        Exception? failure = null;
        try
        {
            own = await catalog.ExecuteAsync(request, cancellationToken).ConfigureAwait(false);
            if (own.IsFound || !own.IsValidBarcode)
                return own;
        }
        catch (Exception ex) when (ex is BarcodeLookupUnavailableException or HttpRequestException or IOException ||
                                   (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // Our server is out of reach; the product may still be known outside.
            failure = ex;
        }

        var barcode = BarcodeModel.Create(request.BarcodeText, (BarcodeFormat)request.Symbology);
        if (!barcode.IsValid)
            return new BarcodeLookupResult(false, false, barcode.RawValue, null, barcode.ErrorMessage);

        // Only retail product numbers exist there; a Code 128 label is a shop's or a parcel's own code.
        if (!barcode.NormalizedValue.All(char.IsAsciiDigit) || barcode.NormalizedValue.Length is not (8 or 13 or 14))
            return own ?? throw new BarcodeLookupUnavailableException(failure!);

        PackagedFoodLabel? label;
        try
        {
            label = await source.FindAsync(barcode.NormalizedValue, cancellationToken).ConfigureAwait(false);
        }
        catch (BarcodeLookupUnavailableException) when (own is not null)
        {
            // "Not in our catalog" is known, "does not exist" is not: the code is kept and she can type the label.
            return own with { IsOutsideSourceUnavailable = true };
        }

        if (label is null)
            return own ?? new BarcodeLookupResult(false, true, barcode.NormalizedValue, null, "Food item not found for barcode.");
        if (!label.IsComplete)
            return new BarcodeLookupResult(false, true, barcode.NormalizedValue, null, "The product's nutrition is incomplete.")
            {
                KnownLabel = label
            };

        var item = new FoodCatalogItemDto(0, label.Name!, label.Calories, label.Protein, label.Carbs, label.Fats,
            label.ServingGrams ?? ReferenceGrams, FoodPortionMassRule.GramUnit, null,
            FoodCatalogProvenanceRule.OpenFoodFactsSourceKey, string.Empty, true);
        return new BarcodeLookupResult(true, true, barcode.NormalizedValue,
            item with { NutritionSummary = FoodCatalogNutritionSummary.Build(item) }, null)
        {
            KnownLabel = label
        };
    }

    /// <summary>The outside lookup runs on the phone, whose session already names the account.</summary>
    public Task<BarcodeLookupResult> ExecuteAsync(BarcodeLookupRequest request, Guid? ownerUserId, CancellationToken cancellationToken = default) =>
        ownerUserId is null
            ? ExecuteAsync(request, cancellationToken)
            : catalog.ExecuteAsync(request, ownerUserId, cancellationToken);

    /// <summary>The personal food to store for a label per 100 g: its values for one serving, and the code.</summary>
    public static CreateCustomFoodRequest ToPersonalFood(string barcode, PackagedFoodLabel label, bool isOpenFoodFacts)
    {
        ArgumentNullException.ThrowIfNull(label);
        var serving = label.ServingGrams ?? ReferenceGrams;
        return new CreateCustomFoodRequest(label.Name!, serving, FoodPortionMassRule.GramUnit,
            PerServing(label.Calories) ?? 0f, PerServing(label.Protein) ?? 0f, PerServing(label.Carbs) ?? 0f, PerServing(label.Fats) ?? 0f,
            label.Brand, PerServing(label.Iron), PerServing(label.VitaminB12), PerServing(label.VitaminD), PerServing(label.Calcium),
            barcode, isOpenFoodFacts ? FoodCatalogProvenanceRule.OpenFoodFactsDataType : null, PerServing(label.Fiber), PerServing(label.VitaminC),
            PerServing(label.VitaminA), PerServing(label.VitaminB6), PerServing(label.Folate), PerServing(label.Magnesium),
            PerServing(label.Zinc), PerServing(label.Potassium));

        float? PerServing(float? per100) => per100 * serving / ReferenceGrams;
    }
}
