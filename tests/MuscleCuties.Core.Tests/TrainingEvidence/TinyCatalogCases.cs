namespace MuscleCuties.Core.Tests.TrainingEvidence;

// All IDs and training slots are fictional test data; these are not clinical recommendations.
// In this deliberately small universe a slot has room for exactly one movement. The table is
// a hand enumeration of allowable (slot, movement) pairs, not a second production planner.
internal sealed record FixtureMovement(int Id, string Name, string Gear);
internal sealed record AllowedSlot(DayOfWeek Day, int Movement);
internal sealed record TinyCase(string Id, int RequestedSlots, DayOfWeek[] Available, int[] Candidates,
    int[] Excluded, AllowedSlot[] Permitted, AllowedSlot[] ConstructedOutput, string Expected);

internal static class TinyCatalogCases
{
    public const string Version = "tiny-public/v1";
    public const int SitToStand = 440201, BandRow = 440202, WallPress = 440203, MachinePress = 440204;
    public static readonly FixtureMovement[] Catalog =
    [
        new(SitToStand, "sit-to-stand", "none"), new(BandRow, "band-row", "band"),
        new(WallPress, "wall-press", "none"), new(MachinePress, "machine-press", "machine")
    ];
    public static string OrderedDigest => ScenarioSet.Digest(Version + "\n" + string.Join("\n",
        Catalog.Select(m => FormattableString.Invariant($"{m.Id}|{m.Name}|{m.Gear}"))));

    // Independent, input-only positive control for the public V2 source adapter with this catalog.
    // Monday/full body: squat 440201 + push 440203 (no gear), pull 440202 (confirmed band);
    // no pain or exclusions, six-minute warm-up and 3 × (1 setup + 1 warm-up set +
    // 2 × 12 reps × 3 seconds / 60 + 120 seconds rest / 60) = 21.6 minutes, below 90.
    // Unavailable movement families produce coverage advisories in V2, not a minimum slot count.
    // Legacy/canonical require additional warm-up/cooldown inputs, so this is NOT proof for them.
    internal const string MondayBandWitness = "v2-mon-band-fullbody-90";
    private static readonly Scenario MondayBandProfile = new(
        MuscleCuties.Core.Models.Enums.Users.UserGoal.FatLoss,
        MuscleCuties.Core.Models.Enums.Users.TrainingExperienceLevel.Beginner, 1, 90,
        EquipmentAnswer.RestrictedBand, ExclusionAnswer.Empty, PainAnswer.None,
        HistoryAnswer.Established, PriorityAnswer.Strength);
    internal static string? PositiveWitness(string path, Scenario row) =>
        path == "v2" && row == MondayBandProfile ? MondayBandWitness : null;

    private const DayOfWeek Mon = DayOfWeek.Monday, Thu = DayOfWeek.Thursday;
    // ConstructedOutput is a classifier witness. It is never presented as an engine observation.
    public static readonly TinyCase[] All =
    [
        new("reduced-one-slot", 2, [Mon], [SitToStand], [],
            [new(Mon, SitToStand)], [new(Mon, SitToStand)], "reduced"),
        new("no-legal-choice", 1, [Mon], [BandRow], [BandRow], [], [], "impossible"),
        new("known-solution-not-returned", 1, [Thu], [WallPress, BandRow], [BandRow],
            [new(Thu, WallPress)], [], "solver-miss"),
        new("contraindicated-choice", 1, [Mon], [MachinePress, WallPress], [MachinePress],
            [new(Mon, WallPress)], [new(Mon, MachinePress)], "unsafe-output")
    ];
}
