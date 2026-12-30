using MuscleCuties.Infrastructure.PostgreSql.Models.Catalog;
using Npgsql;

namespace MuscleCuties.Infrastructure.PostgreSql.Nutrition.Overview;

/// <summary>A shared product's per-100 g values, and which nutrients were taken from a similar generic food.</summary>
public sealed record SharedProduct(FoodItem Food, IReadOnlyList<string> Estimated);

/// <summary>
/// Reads the shared product database, which lives outside the EF model. A nutrient the product does not state is taken
/// from the generic food its <c>similar_code</c> points to and reported as estimated. Without one it stays unknown.
/// </summary>
internal static class SharedProductNutrientReader
{
    // The tables store real; the diary counts in decimal.
    private const string Columns = """
        code, name, estimated_nutrients AS "EstimatedBits",
        fiber::numeric AS "Fiber", vitamin_a::numeric AS "VitaminA", vitamin_c::numeric AS "VitaminC", vitamin_d::numeric AS "VitaminD",
        vitamin_b6::numeric AS "VitaminB6", vitamin_b12::numeric AS "VitaminB12", folate::numeric AS "Folate", calcium::numeric AS "Calcium",
        iron::numeric AS "Iron", magnesium::numeric AS "Magnesium", zinc::numeric AS "Zinc", potassium::numeric AS "Potassium",
        kcal::numeric AS "Calories", protein::numeric AS "Protein", carbs::numeric AS "Carbs", fat::numeric AS "Fats"
        """;

    private const string Query = $"""
        SELECT {Columns}, similar_code AS "SimilarCode" FROM catalog.off_products WHERE code = ANY(@codes)
        UNION ALL
        SELECT {Columns}, similar_code AS "SimilarCode" FROM catalog.brand_products WHERE code = ANY(@codes)
        UNION ALL
        SELECT {Columns}, NULL AS "SimilarCode" FROM catalog.generic_foods WHERE code = ANY(@codes)
        """;

    /// <summary>The products named by the codes; a code no table holds is left out.</summary>
    public static async Task<IReadOnlyDictionary<string, SharedProduct>> LoadAsync(
        PostgresDbContext context, IReadOnlyCollection<string> codes, CancellationToken cancellationToken)
    {
        if (codes.Count == 0)
            return new Dictionary<string, SharedProduct>(StringComparer.Ordinal);

        var rows = await ReadAsync(context, codes, cancellationToken).ConfigureAwait(false);
        var similar = (await ReadAsync(context, [.. rows.Select(row => row.SimilarCode).OfType<string>().Distinct()], cancellationToken)
            .ConfigureAwait(false)).ToDictionary(row => row.Code, StringComparer.Ordinal);
        return rows.ToDictionary(row => row.Code,
            row => Merge(row, row.SimilarCode is null ? null : similar.GetValueOrDefault(row.SimilarCode)), StringComparer.Ordinal);
    }

    private static async Task<List<Row>> ReadAsync(
        PostgresDbContext context, IReadOnlyCollection<string> codes, CancellationToken cancellationToken) =>
        codes.Count == 0
            ? []
            : await context.Database.SqlQueryRaw<Row>(Query, new NpgsqlParameter("codes", codes.ToArray()))
                .ToListAsync(cancellationToken).ConfigureAwait(false);

    // Bit positions of estimated_nutrients: fiber is bit 0, then the table's nutrient columns in order.
    private const int FiberBit = 0, IronBit = 3, VitaminB12Bit = 4, VitaminCBit = 5, VitaminDBit = 6, VitaminABit = 7,
        VitaminB6Bit = 8, FolateBit = 9, CalciumBit = 10, MagnesiumBit = 11, ZincBit = 12, PotassiumBit = 13;

    private static SharedProduct Merge(Row own, Row? similar)
    {
        var estimated = new List<string>();
        decimal? Take(string label, int bit, decimal? value, decimal? standIn)
        {
            if (value is null ? standIn is not null : (own.EstimatedBits & (1 << bit)) != 0)
                estimated.Add(label);
            return value ?? standIn;
        }

        // Energy and macros come from the label only; an estimate stands in for fibre, vitamins and minerals.
        var food = new FoodItem
        {
            SeedCode = own.Code,
            Name = own.Name,
            Calories = own.Calories,
            Protein = own.Protein,
            Carbs = own.Carbs,
            Fats = own.Fats,
            Fiber = Take("Fiber", FiberBit, own.Fiber, similar?.Fiber),
            VitaminA = Take("Vitamin A", VitaminABit, own.VitaminA, similar?.VitaminA),
            VitaminC = Take("Vitamin C", VitaminCBit, own.VitaminC, similar?.VitaminC),
            VitaminD = Take("Vitamin D", VitaminDBit, own.VitaminD, similar?.VitaminD),
            VitaminB6 = Take("Vitamin B6", VitaminB6Bit, own.VitaminB6, similar?.VitaminB6),
            VitaminB12 = Take("Vitamin B12", VitaminB12Bit, own.VitaminB12, similar?.VitaminB12),
            Folate = Take("Folate", FolateBit, own.Folate, similar?.Folate),
            Calcium = Take("Calcium", CalciumBit, own.Calcium, similar?.Calcium),
            Iron = Take("Iron", IronBit, own.Iron, similar?.Iron),
            Magnesium = Take("Magnesium", MagnesiumBit, own.Magnesium, similar?.Magnesium),
            Zinc = Take("Zinc", ZincBit, own.Zinc, similar?.Zinc),
            Potassium = Take("Potassium", PotassiumBit, own.Potassium, similar?.Potassium)
        };
        return new SharedProduct(food, estimated);
    }

    private sealed record Row(
        string Code, string Name, int EstimatedBits, decimal? Fiber, decimal? VitaminA, decimal? VitaminC, decimal? VitaminD,
        decimal? VitaminB6, decimal? VitaminB12, decimal? Folate, decimal? Calcium, decimal? Iron, decimal? Magnesium,
        decimal? Zinc, decimal? Potassium, decimal? Calories, decimal? Protein, decimal? Carbs, decimal? Fats,
        string? SimilarCode);
}
