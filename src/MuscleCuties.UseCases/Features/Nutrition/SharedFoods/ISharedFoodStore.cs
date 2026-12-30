using BarcodeModel = MuscleCuties.Core.Domain.Nutrition.Barcode;

namespace MuscleCuties.UseCases.Features.Nutrition.SharedFoods;

/// <summary>A food to report, by the key the search returned it with.</summary>
public sealed record ReportSharedFoodRequest(string FoodKey);

/// <summary>Foods people made visible to everyone, the reports about them, and barcodes nobody could resolve.</summary>
public interface ISharedFoodStore
{
    /// <summary>The keys of her own foods that currently have a shared copy.</summary>
    Task<IReadOnlyList<string>> GetSharedFoodKeysAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Removes the shared copy of her food. Her own food stays.</summary>
    Task UnshareAsync(Guid userId, Guid userFoodItemId, CancellationToken cancellationToken = default);

    /// <summary>Counts one report per person. False when no such shared food is visible.</summary>
    Task<bool> ReportAsync(Guid userId, string foodKey, CancellationToken cancellationToken = default);

    /// <summary>Counts a product code the catalog does not know, without saying who scanned it.</summary>
    Task CountBarcodeMissAsync(BarcodeModel barcode, CancellationToken cancellationToken = default);
}
