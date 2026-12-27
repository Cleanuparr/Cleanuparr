namespace Cleanuparr.StressTests.Seeder;

public sealed record SeederSizes(
    long Events,
    long ManualEvents,
    long Strikes,
    long DownloadItems,
    long JobRuns,
    long SeekerHistory,
    long SeekerCycles,
    long CustomFormatScoreEntries,
    long CustomFormatScoreHistory);
