namespace Cleanuparr.StressTests.Driver;

public sealed record LongRunMemorySummary(
    long StartBytes,
    long AfterTenMinutesBytes,
    long EndBytes,
    double GrowthPerHourSecondHalf);
