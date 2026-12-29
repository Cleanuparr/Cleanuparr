using Cleanuparr.StressTests.Driver;

namespace Cleanuparr.StressTests.Summary;

public sealed record ComparisonScenario(
    string Scenario,
    bool Skipped,
    bool Invalid,
    int Failures,
    int FailedChecks,
    int Checks,
    int Repeat,
    IReadOnlyDictionary<string, MetricStatistics> Aggregates,
    IReadOnlyDictionary<string, double> ScenarioMetrics,
    double? PeakAnonBytes,
    double? SettledAnonBytes,
    double? CpuTimeMs,
    double? DurationMs,
    double? DatabaseSizeAfterBytes,
    double? DatabaseSizeBeforeBytes,
    double? AppSizeBytes,
    double? StartupMs,
    double? MemoryAfterOneMinuteBytes);
