namespace Cleanuparr.StressTests.Driver;

public sealed record StressRunMetrics(
    int Iteration,
    long PeakAnonBytes,
    long BaselineAnonBytes,
    long PeakCurrentBytes,
    long PeakFileBytes,
    long SettledAnonBytes,
    long SettledCurrentBytes,
    long SettledFileBytes,
    long DurationMs,
    long? JobDurationMs,
    long CpuTimeMs,
    long? DatabaseSizeBeforeBytes,
    long? DatabaseSizeAfterBytes,
    DateTimeOffset StartedAtUtc);
