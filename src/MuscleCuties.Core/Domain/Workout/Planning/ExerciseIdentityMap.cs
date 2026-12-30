using System.Globalization;
using System.Text.RegularExpressions;

namespace MuscleCuties.Core.Domain.Workout.Planning;

/// <summary>A catalog exercise as the client knows it: public id, code and display name.</summary>
public readonly record struct PublicExerciseIdentity(int Id, string Code, string Name);

/// <summary>A planner exercise definition: definition id, display name and the engine number it was reviewed from.</summary>
public readonly record struct ExerciseDefinitionIdentity(int Id, string Name, int? SourceExerciseId);

/// <summary>
///     Translates between the two exercise id spaces. Public ids (catalog exercises) drive pictures, cues and names on
///     the client. Definition ids drive the planner, V2 progression and V2 history. The two sequences overlap, so a bare
///     number proves nothing. A pair is linked only through the engine code (ENGINE_n points at SourceExerciseId n) and
///     only when both names agree. Everything else fails closed: a caller gets null and must drop the evidence.
/// </summary>
public sealed class ExerciseIdentityMap
{
    private static readonly Regex EngineCode = new("^ENGINE_(\\d+)$", RegexOptions.CultureInvariant);

    private readonly IReadOnlyDictionary<int, int> _definitionByPublic;
    private readonly IReadOnlyDictionary<int, int> _publicByDefinition;
    private readonly IReadOnlyDictionary<int, string> _publicNames;

    private ExerciseIdentityMap(IReadOnlyDictionary<int, int> definitionByPublic,
        IReadOnlyDictionary<int, int> publicByDefinition, IReadOnlyDictionary<int, string> publicNames)
    {
        _definitionByPublic = definitionByPublic;
        _publicByDefinition = publicByDefinition;
        _publicNames = publicNames;
    }

    /// <summary>A map with no links: every translation returns null.</summary>
    public static ExerciseIdentityMap Empty { get; } = new(
        new Dictionary<int, int>(), new Dictionary<int, int>(), new Dictionary<int, string>());

    /// <summary>Links each public exercise to the one definition whose engine number matches its ENGINE_n code.</summary>
    public static ExerciseIdentityMap Create(IEnumerable<PublicExerciseIdentity> publicExercises,
        IEnumerable<ExerciseDefinitionIdentity> definitions)
    {
        ArgumentNullException.ThrowIfNull(publicExercises);
        ArgumentNullException.ThrowIfNull(definitions);
        var definitionsByEngine = definitions.Where(definition => definition.SourceExerciseId is not null)
            .GroupBy(definition => definition.SourceExerciseId!.Value)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());
        var definitionByPublic = new Dictionary<int, int>();
        var publicByDefinition = new Dictionary<int, int>();
        var publicNames = new Dictionary<int, string>();
        foreach (var exercise in publicExercises)
        {
            publicNames[exercise.Id] = exercise.Name;
            var match = EngineCode.Match(exercise.Code ?? string.Empty);
            if (!match.Success || !int.TryParse(match.Groups[1].ValueSpan, NumberStyles.None,
                    CultureInfo.InvariantCulture, out var engine))
                continue;
            if (!definitionsByEngine.TryGetValue(engine, out var definition))
                continue;
            if (!SameName(definition.Name, exercise.Name))
                continue;
            definitionByPublic[exercise.Id] = definition.Id;
            publicByDefinition[definition.Id] = exercise.Id;
        }

        return new ExerciseIdentityMap(definitionByPublic, publicByDefinition, publicNames);
    }

    /// <summary>The public id of a planner definition, or null when no public exercise is linked to it.</summary>
    public int? PublicIdForDefinition(int definitionId) =>
        _publicByDefinition.TryGetValue(definitionId, out var publicId) ? publicId : null;

    /// <summary>
    ///     The definition of a stored public id whose space is already known (a legacy day row). No name is needed,
    ///     because the id space itself is the evidence.
    /// </summary>
    public int? DefinitionIdForPublic(int publicId) =>
        _definitionByPublic.TryGetValue(publicId, out var definitionId) ? definitionId : null;

    /// <summary>
    ///     The definition of a recorded public id, proven by the name that was recorded with it. A missing or
    ///     different name returns null, so the caller drops the record instead of crediting another exercise.
    /// </summary>
    public int? DefinitionIdForRecordedPublic(int publicId, string? recordedName)
    {
        if (string.IsNullOrWhiteSpace(recordedName) || !_publicNames.TryGetValue(publicId, out var publicName))
            return null;
        if (!SameName(recordedName, publicName))
            return null;
        return DefinitionIdForPublic(publicId);
    }

    /// <summary>Compares names ignoring case, spaces and punctuation, so "Chest-Supported Row" equals "Chest Supported Row".</summary>
    /// <summary>
    ///     The public id of a stored set-log id whose space is not known. A V2 session can hold public ids from the
    ///     live writer and definition ids from the completion writer, so the recorded name decides. The id reads as a
    ///     public id, or as a definition id that is linked to a public exercise. Two readings that name the same
    ///     exercise agree, and any other mix is ambiguous and returns null.
    /// </summary>
    public int? PublicIdForRecordedStoredId(int storedId, string? recordedName, string? definitionName)
    {
        if (string.IsNullOrWhiteSpace(recordedName)) return null;
        var publicMatches = _publicNames.TryGetValue(storedId, out var publicName) && SameName(recordedName, publicName);
        var definitionMatches = definitionName is not null && SameName(recordedName, definitionName);
        if (publicMatches && definitionMatches)
            return PublicIdForDefinition(storedId) == storedId ? storedId : null;
        if (publicMatches) return storedId;
        return definitionMatches ? PublicIdForDefinition(storedId) : null;
    }

    /// <summary>Compares two exercise names, ignoring case, spacing and punctuation.</summary>
    public static bool SameName(string? left, string? right)
    {
        var a = Normalize(left);
        return a.Length > 0 && a == Normalize(right);
    }

    private static string Normalize(string? name) =>
        string.IsNullOrWhiteSpace(name) ? string.Empty
            : new string(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
