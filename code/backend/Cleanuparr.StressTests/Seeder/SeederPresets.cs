namespace Cleanuparr.StressTests.Seeder;

public static class SeederPresets
{
    public const string DefaultPreset = "small";

    public static SeederSizes Resolve(string name) => name.Trim().ToLowerInvariant() switch
    {
        "small" => new SeederSizes(
            Events: 10_000,
            ManualEvents: 100,
            Strikes: 2_500,
            DownloadItems: 1_000,
            JobRuns: 3_000,
            SeekerHistory: 1_000,
            SeekerCycles: 100,
            CustomFormatScoreEntries: 1_000,
            CustomFormatScoreHistory: 1_000),
        "medium" => new SeederSizes(
            Events: 100_000,
            ManualEvents: 1_000,
            Strikes: 25_000,
            DownloadItems: 10_000,
            JobRuns: 30_000,
            SeekerHistory: 10_000,
            SeekerCycles: 1_000,
            CustomFormatScoreEntries: 10_000,
            CustomFormatScoreHistory: 10_000),
        "large" => new SeederSizes(
            Events: 1_000_000,
            ManualEvents: 10_000,
            Strikes: 250_000,
            DownloadItems: 100_000,
            JobRuns: 300_000,
            SeekerHistory: 100_000,
            SeekerCycles: 10_000,
            CustomFormatScoreEntries: 100_000,
            CustomFormatScoreHistory: 100_000),
        _ => throw new ArgumentException($"unknown seed preset '{name}'. Expected small, medium or large."),
    };
}
