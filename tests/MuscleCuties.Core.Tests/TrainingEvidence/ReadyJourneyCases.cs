namespace MuscleCuties.Core.Tests.TrainingEvidence;

// These are addressable examples in the frozen fictional population, not additional participants.
internal static class ReadyJourneyCases
{
    internal const string Gym20 = "v1-b27ca8b4911f2c51a5508385",
        Gym10 = "v1-e433fb265d2584ed94ba0e1a",
        NoOptional = "v1-288492c8d2e6cddeecc1644d",
        SystemicStop = "v1-140988af7165bae764076224";
    internal static Observation At(string id, string path) =>
        GenerationPaths.Run(ScenarioSet.Replay(id)).Single(p => p.Path == path).Result;
}
