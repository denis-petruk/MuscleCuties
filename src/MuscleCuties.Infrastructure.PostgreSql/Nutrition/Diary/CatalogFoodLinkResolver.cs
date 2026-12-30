using MuscleCuties.Infrastructure.PostgreSql.Nutrition.Overview;

namespace MuscleCuties.Infrastructure.PostgreSql.Nutrition.Diary;

/// <summary>
/// Decides which optional catalog codes a diary write may keep. A code is kept only when it names a shared catalog food
/// or product, matched exactly on its immutable code. An unknown, malformed or empty code becomes null and never
/// fails the write, and a food is never matched by its name.
/// </summary>
internal static class CatalogFoodLinkResolver
{
    /// <summary>The longest seed code the catalog can hold; a longer value cannot name a catalog food.</summary>
    public const int MaximumSeedCodeLength = 64;

    /// <summary>The subset of the given codes that name a shared catalog food, read in one query.</summary>
    public static async Task<IReadOnlySet<string>> KnownSeedCodesAsync(
        PostgresDbContext context, IEnumerable<string?> codes, CancellationToken cancellationToken)
    {
        var candidates = codes.Where(IsWellFormed).Select(code => code!).Distinct(StringComparer.Ordinal).ToArray();
        if (candidates.Length == 0)
            return new HashSet<string>(StringComparer.Ordinal);
        var known = await context.CatalogFoodItems.AsNoTracking()
            .Where(food => candidates.Contains(food.SeedCode))
            .Select(food => food.SeedCode)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var products = await SharedProductNutrientReader.LoadAsync(
            context, [.. candidates.Except(known, StringComparer.Ordinal)], cancellationToken).ConfigureAwait(false);
        return known.Concat(products.Keys).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The code to store: the given one when the catalog knows it, otherwise null.</summary>
    public static string? Keep(string? code, IReadOnlySet<string> known) =>
        code is not null && known.Contains(code) ? code : null;

    /// <summary>
    /// The code to store when an existing diary row is saved. A request that carries a code is authoritative (Keep).
    /// A request without one is an older app that does not know the link: it keeps the existing link while the
    /// entry's name is unchanged, and clears it when the name changes, because the link then names another food.
    /// </summary>
    public static string? ResolveOnSave(string? requestedCode, string? existingCode, string? existingName,
        string? newName, IReadOnlySet<string> known)
    {
        if (requestedCode is not null) return Keep(requestedCode, known);
        return existingCode is not null && string.Equals(existingName, newName, StringComparison.Ordinal)
            ? existingCode
            : null;
    }

    private static bool IsWellFormed(string? code) =>
        !string.IsNullOrWhiteSpace(code) && code.Length <= MaximumSeedCodeLength;
}
