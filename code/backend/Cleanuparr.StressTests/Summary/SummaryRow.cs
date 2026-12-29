namespace Cleanuparr.StressTests.Summary;

public sealed record SummaryRow(
    string Scenario,
    bool Passed,
    int Checks,
    string KeyMetric,
    string Failure,
    bool Skipped = false);
