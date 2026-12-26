namespace Cleanuparr.StressTests.Driver;

public sealed record SeedingRuleDescription(
    string Name,
    IReadOnlyList<string> Categories,
    IReadOnlyList<string> TrackerPatterns,
    IReadOnlyList<string> TagsAny,
    IReadOnlyList<string> TagsAll,
    int Priority,
    double MaxRatio,
    double MinSeedTime,
    double MaxSeedTime);
