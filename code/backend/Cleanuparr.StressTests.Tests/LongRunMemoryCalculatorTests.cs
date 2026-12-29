using Cleanuparr.StressTests.Driver;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class LongRunMemoryCalculatorTests
{
    [Fact]
    public void Calculates_start_ten_minutes_end_and_second_half_growth_per_hour()
    {
        List<MemoryTimelinePoint> timeline =
        [
            new MemoryTimelinePoint(0, 100, 100, 0),
            new MemoryTimelinePoint(5 * 60 * 1000, 120, 120, 0),
            new MemoryTimelinePoint(10 * 60 * 1000, 140, 140, 0),
            new MemoryTimelinePoint(30 * 60 * 1000, 200, 200, 0),
            new MemoryTimelinePoint(45 * 60 * 1000, 220, 220, 0),
            new MemoryTimelinePoint(60 * 60 * 1000, 260, 260, 0),
        ];

        LongRunMemorySummary summary = LongRunMemoryCalculator.Calculate(timeline);

        summary.StartBytes.ShouldBe(100);
        summary.AfterTenMinutesBytes.ShouldBe(140);
        summary.EndBytes.ShouldBe(260);
        summary.GrowthPerHourSecondHalf.ShouldBe(120);
    }

    [Fact]
    public void Empty_timeline_yields_zeroes_and_short_timeline_uses_the_end_value()
    {
        LongRunMemoryCalculator.Calculate([]).ShouldBe(new LongRunMemorySummary(0, 0, 0, 0));

        LongRunMemorySummary shortRun = LongRunMemoryCalculator.Calculate(
        [
            new MemoryTimelinePoint(0, 100, 100, 0),
            new MemoryTimelinePoint(1000, 110, 110, 0),
        ]);

        shortRun.StartBytes.ShouldBe(100);
        shortRun.AfterTenMinutesBytes.ShouldBe(110);
        shortRun.EndBytes.ShouldBe(110);
    }
}
