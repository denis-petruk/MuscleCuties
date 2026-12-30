using System.Security.Cryptography;
using System.Text;
using MuscleCuties.Core.Models.Enums.Users;

namespace MuscleCuties.Core.Tests.TrainingEvidence;

internal enum EquipmentAnswer { Omitted, None, KnownGym, RestrictedBand }
internal enum ExclusionAnswer { Omitted, Empty, One, All }
internal enum PainAnswer { Omitted, None, Present, RedFlag }
internal enum HistoryAnswer { Omitted, Empty, Beginner, Established, Returning }
internal enum PriorityAnswer { Omitted, Empty, Strength }

// Mask bit zero is Monday. null/0 mean different things (no answer vs explicitly empty).
internal sealed record Scenario(UserGoal Goal, TrainingExperienceLevel? Experience = null,
    int? DayMask = null, int? Minutes = null, EquipmentAnswer Equipment = EquipmentAnswer.Omitted,
    ExclusionAnswer Exclusions = ExclusionAnswer.Omitted, PainAnswer Pain = PainAnswer.Omitted,
    HistoryAnswer History = HistoryAnswer.Omitted, PriorityAnswer Priority = PriorityAnswer.Omitted)
{
    // Neither is observed anywhere in v1; adapters must not default either to a phase or intake.
    public string? CyclePhase => null;
    public decimal? ReportedEnergyIntake => null;
    public string Key => FormattableString.Invariant(
        $"{Goal}|{Experience?.ToString() ?? "~"}|{Number(DayMask)}|{Number(Minutes)}|{Equipment}|{Exclusions}|{Pain}|{History}|{Priority}");
    public string Id => "v1-" + ScenarioSet.Digest(ScenarioSet.Version + "|" + Key)[..24];

    private static string Number(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "~";
}

internal static class ScenarioSet
{
    public const string Version = "training-matrix/v1";
    public const string SourceRevision = "90628138c799827fef77234d023a583d16e163f7";
    public const uint Seed = 4402;
    public static readonly DateOnly LocalDate = new(2026, 1, 5);
    public const int Size = 1024;

    // The dimension space and its order are part of the replay contract, not runtime defaults.
    internal static readonly UserGoal[] Goals = [UserGoal.FatLoss, UserGoal.MuscleTone, UserGoal.Strength, UserGoal.MaintainHealth];
    internal static readonly TrainingExperienceLevel?[] Experience =
        [null, TrainingExperienceLevel.Unknown, TrainingExperienceLevel.Beginner, TrainingExperienceLevel.Intermediate, TrainingExperienceLevel.Advanced];
    internal static readonly int?[] Minutes = [null, 0, 10, 20, 30, 45, 60, 75, 90];
    internal static readonly int?[] Masks = [null, 0, 1, 3, 9, 7, 21, 15, 85, 31, 87, 63, 95, 127];

    public static IEnumerable<(string Name, Scenario Case)> Boundaries()
    {
        // Start with deliberately sparse cases, independent of sampler coverage.
        foreach (var goal in Goals)
            foreach (var minutes in Minutes)
                yield return ("goal-time", new(goal, Minutes: minutes));
        foreach (var level in Experience)
            foreach (var mask in Masks)
                yield return ("experience-availability", new(UserGoal.Strength, level, mask));
        foreach (var equipment in Enum.GetValues<EquipmentAnswer>())
            foreach (var excluded in Enum.GetValues<ExclusionAnswer>())
                yield return ("equipment-exclusions", new(UserGoal.Strength, Equipment: equipment, Exclusions: excluded));
        foreach (var pain in Enum.GetValues<PainAnswer>())
            foreach (var history in Enum.GetValues<HistoryAnswer>())
                yield return ("pain-history", new(UserGoal.Strength, Pain: pain, History: history));
    }

    public static IReadOnlyList<Scenario> Build()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var cases = new List<Scenario>(Size);
        void Add(Scenario row) { if (seen.Add(row.Key)) cases.Add(row); }
        foreach (var (_, scenario) in Boundaries()) Add(scenario);

        // Versioned PRNG (not System.Random) so runtime upgrades cannot change the population.
        uint state = Seed;
        T Pick<T>(T[] values)
        {
            state = unchecked(state * 1664525u + 1013904223u);
            return values[(int)(((ulong)state * (uint)values.Length) >> 32)];
        }
        var equipment = Enum.GetValues<EquipmentAnswer>();
        var exclusions = Enum.GetValues<ExclusionAnswer>();
        var pain = Enum.GetValues<PainAnswer>();
        var history = Enum.GetValues<HistoryAnswer>();
        var priority = Enum.GetValues<PriorityAnswer>();
        while (cases.Count < Size)
            Add(new(Pick(Goals), Pick(Experience), Pick(Masks), Pick(Minutes),
                Pick(equipment), Pick(exclusions), Pick(pain), Pick(history), Pick(priority)));
        return cases.AsReadOnly();
    }

    // Id is derived from semantic values, not enumeration order; replay needs no engine or output file.
    public static Scenario Replay(string id) => Build().Single(x => x.Id == id);
    public static string Digest(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    public static string OrderedDigest(IEnumerable<Scenario> rows) =>
        Digest(string.Join("\n", rows.Select(s => s.Key)));
}
