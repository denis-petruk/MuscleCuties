using System.Text.Json;
using System.Text.Json.Serialization;

namespace MuscleCuties.Core.Tests.TrainingEvidence;

internal sealed record PathRow(string Path, Observation Output, Verdict Verdict,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? IndependentPositiveWitness);
internal sealed record CaseRows(string Id, string Inputs, string[] Missing, PathRow[] Paths);

internal static class BaselineReport
{
    internal static readonly JsonSerializerOptions Format = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    public static string Json<T>(T value) => JsonSerializer.Serialize(value, Format);
    internal static CaseRows Evaluate(Scenario s)
    {
        var missing = new List<string> { "cycle", "energy-intake" };
        if (s.Experience is null) missing.Add("experience");
        if (s.DayMask is null) missing.Add("weekdays");
        if (s.Minutes is null) missing.Add("minutes");
        if (s.Equipment == EquipmentAnswer.Omitted) missing.Add("equipment");
        if (s.Exclusions == ExclusionAnswer.Omitted) missing.Add("exclusions");
        if (s.Pain == PainAnswer.Omitted) missing.Add("pain");
        if (s.History == HistoryAnswer.Omitted) missing.Add("history");
        if (s.Priority == PriorityAnswer.Omitted) missing.Add("priority");
        return new(s.Id, s.Key, missing.ToArray(), GenerationPaths.Run(s).Select(x =>
            Observe(s, x.Path, x.Result)).ToArray());
    }

    internal static PathRow Observe(Scenario s, string path, Observation output) =>
        new(path, output, OutcomeClassifier.For(s, output, path), TinyCatalogCases.PositiveWitness(path, s));

    public static CaseRows[] Run() => ScenarioSet.Build().Select(Evaluate).ToArray();

    public static string Export(CaseRows[] cases)
    {
        var paths = cases.SelectMany(c => c.Paths.Select(p => (c.Id, Row: p))).ToArray();
        return Json(new
        {
            recipe = ScenarioSet.Version,
            ScenarioSet.Seed,
            date = ScenarioSet.LocalDate,
            productionSource = ScenarioSet.SourceRevision,
            populationDigest = ScenarioSet.OrderedDigest(ScenarioSet.Build()),
            catalog = TinyCatalogCases.Version,
            catalogDigest = TinyCatalogCases.OrderedDigest,
            population = cases.Length,
            pathObservations = paths.Length,
            skipped = 0,
            keyOrder = "goal|experience|monday-first weekday mask|minute cap|equipment|exclusions|pain|history|priority; ~ = omitted",
            inputCoverage = new
            {
                shared = "Fictional general strength; same goal, date, four movements, known weekdays, duration, exclusions and ordinal profile. Exclusion One excludes wall press. Pain Present means hypothetical shoulder restriction on machine press. No additional training-day frequency requested.",
                gear = "KnownGym is access, not verified gear: Bodyweight-only placeholder, not FullGym, in both inputs. None is explicitly bodyweight only; restrictedBand sets bands yes and dumbbells no. Omitted equipment cannot be expressed in Core's enum; canonical knows the missing answer.",
                legacy = "Nullable profile experience and activity history; Present and RedFlag both represented as current symptoms, no systemic-red-flag field. An omitted pain answer cannot be distinguished from no symptoms here. Unknown weekday assignment stays null.",
                v2 = "Public source adapter calls Core.Generate: fixed fictional adult and UTC, zero observed workout days (not reported history), absent experience maps to beginner, absent weekdays/exclusions become empty. Returning sets detraining; activity history also feeds frequency. Systemic red flag has a dedicated input.",
                canonical = "ForCanonicalUse applied to actual EvaluateLoadedSource for this case, not the stand-alone Core result. Unchanged = bypass by reference. Non-strength mixed activities are counted separately when present.",
                unavailable = "No path has an activity-priority input matching the three fixture levels; the label is retained, never fabricated as glute focus or an exercise rank. No observed cycle, intake, prior swap, accepted plan, actual duration or user behavior.",
                decisions = "ExplicitDecisions counts only exposed decision flags, not all possible questions: canonical style-choice and reduced-volume flags, legacy positive reduced-volume flag; null means not reported. Substitutions require an observed prior selection and replacement; unobserved, never assumed zero.",
                usability = "Offered strength with exercise IDs and positive estimates checked against known caps, scheduled weekdays and explicit synthetic restrictions. Unknown inventory is not a prohibition, but equipment-dependent content cannot receive usable credit without affirmative evidence. Limited V2 can have strength; partial/refused legacy/canonical sections are not offered. This is not persistence, a clinical judgement, or evidence of workout completion."
            },
            missingCounts = cases.SelectMany(c => c.Missing).GroupBy(x => x).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count()),
            positiveWitnessCoverage = cases.SelectMany(c => c.Paths
                .Where(p => p.IndependentPositiveWitness is not null)
                .Select(p => new { c.Id, p.Path, witness = p.IndependentPositiveWitness,
                    evaluated = p.Verdict.Witness == p.IndependentPositiveWitness, p.Verdict.Class })).ToArray(),
            classesByPath = paths.GroupBy(x => x.Row.Path).ToDictionary(g => g.Key, g => OutcomeClassifier.Classes.ToDictionary(
                c => c, c => g.Count(x => x.Row.Verdict.Class == c))),
            statusByPath = paths.GroupBy(x => x.Row.Path).ToDictionary(g => g.Key, g => g.GroupBy(x => x.Row.Output.Status).ToDictionary(s => s.Key, s => s.Count())),
            tinyConstructedNotEngine = TinyCatalogCases.All.Select(t => new { t.Id, verdict = OutcomeClassifier.For(t) }),
            cases
        }) + "\n";
    }
}
