using System.Globalization;
using MuscleCuties.Core.Domain.Nutrition;

namespace MuscleCuties.UseCases.Features.Nutrition.CatalogSearch;

/// <summary>Produces a stable source-qualified identity while preserving the legacy integer field.</summary>
public static class FoodCatalogIdentity
{
    /// <summary>Builds the stable key a food is matched by, so the catalog and her foods cannot collide.</summary>
    public static string ToKey(FoodCatalogCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (candidate.UserFoodItemId is { } userFoodId)
            return $"custom:{userFoodId:N}";
        if (candidate.IsCustom)
            return $"custom-legacy:{candidate.Id.ToString(CultureInfo.InvariantCulture)}";
        // A shared product must not carry a positive integer id: a meal would log the catalog food with that id instead.
        if (candidate is { Id: 0, SeedCode: { } code })
            return code;
        return $"catalog:{candidate.Id.ToString(CultureInfo.InvariantCulture)}";
    }
}
