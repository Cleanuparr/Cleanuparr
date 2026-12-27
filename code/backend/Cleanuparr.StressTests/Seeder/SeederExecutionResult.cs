namespace Cleanuparr.StressTests.Seeder;

public sealed record SeederExecutionResult(
    bool Success,
    string? Error,
    IReadOnlyList<TableVerification> Verification,
    IReadOnlyDictionary<string, long> SeededCounts,
    long ElapsedMs);
