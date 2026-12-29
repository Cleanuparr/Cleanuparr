namespace Cleanuparr.StressTests.Driver;

public sealed record LongRunMemorySummary(
    long StartBytes,
    long AfterTenMinutesBytes,
    long EndBytes,
    double GrowthPerHourSecondHalf);

public static class LongRunMemoryCalculator
{
    public static LongRunMemorySummary Calculate(IReadOnlyList<MemoryTimelinePoint> timeline)
    {
        if (timeline.Count == 0)
        {
            return new LongRunMemorySummary(0, 0, 0, 0);
        }

        List<MemoryTimelinePoint> ordered = timeline.OrderBy(point => point.TimestampMs).ToList();
        MemoryTimelinePoint start = ordered[0];
        MemoryTimelinePoint end = ordered[^1];
        long midpointMs = (start.TimestampMs + end.TimestampMs) / 2;

        MemoryTimelinePoint tenMinutes = NearestAtOrAfter(ordered, start.TimestampMs + 10 * 60 * 1000);
        MemoryTimelinePoint mid = NearestAtOrAfter(ordered, midpointMs);

        double hours = (end.TimestampMs - mid.TimestampMs) / 3_600_000.0;
        double growthPerHour = hours > 0
            ? (end.AnonBytes - mid.AnonBytes) / hours
            : 0;
        return new LongRunMemorySummary(start.AnonBytes, tenMinutes.AnonBytes, end.AnonBytes, growthPerHour);
    }

    private static MemoryTimelinePoint NearestAtOrAfter(IReadOnlyList<MemoryTimelinePoint> ordered, long timestampMs)
    {
        foreach (MemoryTimelinePoint point in ordered)
        {
            if (point.TimestampMs >= timestampMs)
            {
                return point;
            }
        }

        return ordered[^1];
    }
}
