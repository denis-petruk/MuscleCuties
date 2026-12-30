using System.Text.Json.Serialization;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch.Contracts;

namespace MuscleCuties.UseCases.Features.Nutrition.Barcode.Contracts;

/// <summary>Which barcode format was scanned, so a misread can be told from an unknown product.</summary>
public enum BarcodeSymbologyDto
{
    Auto = 0,
    Ean13 = 1,
    UpcA = 2,
    Ean8 = 3,
    UpcE = 4,
    Code128 = 5
}

/// <summary>A scanned code, with the symbology the scanner reported.</summary>
public sealed record BarcodeLookupRequest(
    string BarcodeText,
    BarcodeSymbologyDto Symbology = BarcodeSymbologyDto.Auto
);

/// <summary>The food a code resolves to, or why it did not resolve.</summary>
public sealed record BarcodeLookupResult(
    bool IsFound,
    bool IsValidBarcode,
    string NormalizedBarcode,
    FoodCatalogItemDto? FoodItem,
    string? ErrorMessage
)
{
    /// <summary>What an outside source knows of the product, whether or not it is enough to log. Phone only.</summary>
    [JsonIgnore]
    public PackagedFoodLabel? KnownLabel { get; init; }

    /// <summary>True when our catalog does not know the code and the outside source could not be asked. Phone only.</summary>
    [JsonIgnore]
    public bool IsOutsideSourceUnavailable { get; init; }
}
