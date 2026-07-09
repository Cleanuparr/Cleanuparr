namespace Cleanuparr.StressTests.Driver;

public sealed record ContainerStressReport(
    string Scenario,
    string ArrType,
    int Items,
    int EpisodesPerSeries,
    int Seed,
    long PeakAnonBytes,
    long BaselineAnonBytes,
    long PeakCurrentBytes,
    long PeakFileBytes,
    long DurationMs,
    string? GitSha,
    DateTimeOffset StartedAtUtc);
