using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;

namespace MuscleCuties.Infrastructure.PostgreSql.Nutrition.Overview;

/// <summary>
/// Maps the planner's food seed codes to catalog row ids. Loaded with one query and kept for the process once every
/// code is found; until then each call re-reads only the missing rows, so a catalog seeded later is picked up.
/// </summary>
public sealed class PlanFoodIdCache
{
    private readonly ConcurrentDictionary<string, int> _idBySeedCode = new(StringComparer.Ordinal);
    private volatile bool _complete;

    /// <summary>The catalog id for every requested seed code that exists in the catalog.</summary>
    public async Task<IReadOnlyDictionary<string, int>> GetAsync(
        PostgresDbContext db,
        IReadOnlyCollection<string> seedCodes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (_complete)
            return _idBySeedCode;

        var missing = seedCodes.Where(code => !_idBySeedCode.ContainsKey(code)).ToArray();
        if (missing.Length > 0)
        {
            var rows = await db.CatalogFoodItems.AsNoTracking()
                .Where(food => missing.Contains(food.SeedCode))
                .Select(food => new { food.SeedCode, food.Id })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var row in rows)
                _idBySeedCode[row.SeedCode] = row.Id;
        }
        _complete = seedCodes.All(code => _idBySeedCode.ContainsKey(code));
        return _idBySeedCode;
    }
}
