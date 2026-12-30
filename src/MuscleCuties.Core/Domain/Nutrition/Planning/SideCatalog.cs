using System.Reflection;
using System.Text.Json;
using MuscleCuties.Core.Models.Nutrition.Planning;

namespace MuscleCuties.Core.Domain.Nutrition.Planning;

/// <summary>
/// The sides the planner may add to a meal. Strict: any malformed entry, unknown food, unknown slot or group
/// fails the whole load with every problem listed, so a bad sides file never produces a silently smaller menu.
/// </summary>
public static class SideCatalog
{
    /// <summary>The only allowed side groups, as written in sides.json.</summary>
    public static readonly IReadOnlySet<string> Groups = new HashSet<string>(StringComparer.Ordinal)
    {
        "Drink", "Bread", "Fruit", "Dairy", "Protein", "Nuts", "Vegetable"
    };

    private static readonly IReadOnlySet<string> SlotNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "Breakfast", "Lunch", "Dinner", "Snack"
    };

    /// <summary>Parses sides.json text and checks every entry against the food catalog.</summary>
    public static IReadOnlyList<PlanSide> Parse(string json, MealPlanCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(catalog);
        var problems = new List<string>();
        var sides = new List<PlanSide>();
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("sides.json must be a JSON array.");
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var element in document.RootElement.EnumerateArray())
        {
            var where = $"entry {index++}";
            var side = ReadSide(element, where, problems);
            if (side is null) continue;
            if (!seenIds.Add(side.Id)) problems.Add($"{where}: duplicate id '{side.Id}'");
            if (!catalog.FoodsBySlug.ContainsKey(side.Food)) problems.Add($"{where} '{side.Id}': unknown food '{side.Food}'");
            sides.Add(side);
        }
        if (problems.Count > 0)
            throw new InvalidDataException("sides.json is invalid:\n" + string.Join("\n", problems));
        return sides;
    }

    /// <summary>The sides file shipped inside the Core assembly, parsed against the embedded catalog.</summary>
    public static IReadOnlyList<PlanSide> Embedded(MealPlanCatalog catalog)
    {
        var assembly = typeof(SideCatalog).Assembly;
        using var stream = assembly.GetManifestResourceStream("MealPlan.sides.json")
            ?? throw new InvalidDataException("Embedded meal plan file 'sides.json' is missing.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd(), catalog);
    }

    private static PlanSide? ReadSide(JsonElement element, string where, List<string> problems)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            problems.Add($"{where}: not an object");
            return null;
        }
        var id = Text(element, "id", where, problems);
        var food = Text(element, "food", where, problems);
        var name = Text(element, "name", where, problems);
        var nameRu = Text(element, "nameRu", where, problems);
        var unitHint = Text(element, "unitHint", where, problems);
        var unitHintRu = Text(element, "unitHintRu", where, problems);
        var group = Text(element, "group", where, problems);
        if (group is not null && !Groups.Contains(group)) problems.Add($"{where} '{id}': unknown group '{group}'");
        var slots = new List<string>();
        if (element.TryGetProperty("slots", out var slotArray) && slotArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var slot in slotArray.EnumerateArray())
            {
                var value = slot.ValueKind == JsonValueKind.String ? slot.GetString() : null;
                if (value is null || !SlotNames.Contains(value)) problems.Add($"{where} '{id}': unknown slot '{value ?? "(not text)"}'");
                else slots.Add(value);
            }
            if (slots.Count == 0) problems.Add($"{where} '{id}': no slots");
        }
        else problems.Add($"{where} '{id}': slots must be an array");
        var min = Number(element, "min", where, id, problems);
        var max = Number(element, "max", where, id, problems);
        var step = Number(element, "step", where, id, problems);
        if (min is < 0f || max is < 0f || step is <= 0f) problems.Add($"{where} '{id}': grams must be min >= 0, step > 0");
        if (min is not null && max is not null && max < min) problems.Add($"{where} '{id}': max below min");
        var pairs = "Any";
        if (element.TryGetProperty("pairs", out var pairing))
        {
            pairs = pairing.ValueKind == JsonValueKind.String ? pairing.GetString()! : string.Empty;
            if (pairs is not ("Any" or "Sweet" or "Savoury")) problems.Add($"{where} '{id}': unknown pairs '{pairs}'");
        }
        if (id is null || food is null || name is null || nameRu is null ||
            unitHint is null || unitHintRu is null || group is null || min is null || max is null || step is null)
            return null;
        return new PlanSide(id, food, name, nameRu, slots, min.Value, max.Value, step.Value, unitHint, unitHintRu, group, pairs);
    }

    private static string? Text(JsonElement element, string property, string where, List<string> problems)
    {
        if (element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(value.GetString()))
            return value.GetString();
        problems.Add($"{where}: '{property}' must be non-empty text");
        return null;
    }

    private static float? Number(JsonElement element, string property, string where, string? id, List<string> problems)
    {
        if (element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetDouble(out var number) && float.IsFinite((float)number))
            return (float)number;
        problems.Add($"{where} '{id}': '{property}' must be a finite number");
        return null;
    }
}
