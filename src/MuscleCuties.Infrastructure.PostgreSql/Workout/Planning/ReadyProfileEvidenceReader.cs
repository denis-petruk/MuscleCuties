using MuscleCuties.Core.Models.Enums.Users;
using static MuscleCuties.Core.Domain.Workout.Planning.ReadyFieldState;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;

/// <summary>Reads whole persisted choices; an unrecognized member never turns into a partial answer.</summary>
internal static class ReadyProfileEvidenceReader
{
    public static ReadyProfileEvidence Read(UserProfileRecord? p) => new(p?.ConcurrencyVersion,
        Scalar<UserGoal>(p?.Goal), Scalar<Equipment>(p?.EquipmentLevel), Activities(p),
        Weekdays(p), Minutes(p?.ActivitySessionDurationsJson),
        JsonSet<int>(p?.ExcludedStrengthExerciseIdsJson, element =>
            element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var id) && id > 0 ? id : null));

    private static bool TryChoice<T>(string? text, out T choice) where T : struct, Enum
    {
        choice = default;
        return text is not null && !text.Contains(',') && Enum.TryParse(text, true, out choice) && Enum.IsDefined(choice);
    }

    private static ReadyField<T?> Scalar<T>(string? s) where T : struct, Enum =>
        string.IsNullOrWhiteSpace(s) ? new(Absent) :
        TryChoice<T>(s, out var value) ? new(Present, value) : new(Invalid);

    private static ReadyField<IReadOnlySet<WorkoutActivityType>> Activities(UserProfileRecord? p)
    {
        var raw = p?.PreferredWorkoutActivityTypes;
        if (raw is null || raw.Length == 0)
            return new(
                p is null || p.WorkoutWeekdaysAnswered is false ? Absent : LegacyAmbiguous);
        if (raw.TrimStart().StartsWith('['))
            return JsonSet<WorkoutActivityType>(raw, EnumElement<WorkoutActivityType>);
        var set = new HashSet<WorkoutActivityType>();
        foreach (var token in raw.Split(',', StringSplitOptions.TrimEntries))
        {
            if (!TryChoice<WorkoutActivityType>(token, out var item))
                return new(Invalid);
            set.Add(item);
        }
        return new(Present, set);
    }

    private static T? EnumElement<T>(JsonElement e) where T : struct, Enum =>
        e.ValueKind is JsonValueKind.Number or JsonValueKind.String && TryChoice<T>(e.ToString(), out var value) ? value : null;

    private static ReadyField<IReadOnlySet<DayOfWeek>> Weekdays(UserProfileRecord? p)
    {
        if (p is null) return new(Absent);
        var parsed = JsonSet<DayOfWeek>(p.AvailableWorkoutWeekdaysJson, EnumElement<DayOfWeek>);
        if (parsed.Value is not { } days) return new(Invalid);
        return (p.WorkoutWeekdaysAnswered, days.Count) switch
        {
            (false, 0) => new(Absent),
            (false, _) => new(Invalid),
            (null, 0) => new(LegacyAmbiguous),
            _ => parsed
        };
    }

    private static ReadyField<IReadOnlySet<T>> JsonSet<T>(string? raw, Func<JsonElement, T?> read) where T : struct
    {
        if (raw is null) return new(Absent);
        try
        {
            using var json = JsonDocument.Parse(raw);
            if (json.RootElement.ValueKind == JsonValueKind.Array)
            {
                var items = new HashSet<T>();
                foreach (var e in json.RootElement.EnumerateArray())
                {
                    if (read(e) is not { } item) return new(Invalid);
                    items.Add(item);
                }
                return new(Present, items);
            }
        }
        catch (JsonException) { }
        return new(Invalid);
    }

    private static ReadyField<IReadOnlyDictionary<WorkoutActivityType, int>> Minutes(string? raw)
    {
        if (raw is null) return new(Absent);
        try
        {
            using var json = JsonDocument.Parse(raw);
            if (json.RootElement.ValueKind == JsonValueKind.Object)
            {
                var map = new Dictionary<WorkoutActivityType, int>();
                foreach (var p in json.RootElement.EnumerateObject())
                    if (!TryChoice<WorkoutActivityType>(p.Name, out var activity) ||
                        p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetInt32(out var minutes) ||
                        minutes < 0 || !map.TryAdd(activity, minutes))
                        return new(Invalid);
                return new(Present, map);
            }
        }
        catch (JsonException) { }
        return new(Invalid);
    }
}
