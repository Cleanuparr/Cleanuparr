namespace Cleanuparr.StressTests.Driver;

public sealed record ContainerStressReport(
    string Scenario,
    string ArrType,
    int Items,
    int EpisodesPerSeries,
    int QueueItems,
    int Seed,
    long PeakAnonBytes,
    long BaselineAnonBytes,
    long PeakCurrentBytes,
    long PeakFileBytes,
    long SettledAnonBytes,
    long DurationMs,
    long? JobDurationMs,
    long CpuTimeMs,
    long? DatabaseSizeBeforeBytes,
    long? DatabaseSizeAfterBytes,
    string? GitSha,
    DateTimeOffset StartedAtUtc);
