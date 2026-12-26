using Cleanuparr.StressTests.Driver;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class LatencyStatisticsTests
{
    [Fact]
    public void Computes_min_median_p95_and_max()
    {
        List<double> samples = [.. Enumerable.Range(1, 100).Select(value => (double)value)];

        LatencySummary summary = LatencyStatistics.Calculate(samples);

        summary.Min.ShouldBe(1);
        summary.Median.ShouldBe(50.5);
        summary.P95.ShouldBe(95);
        summary.Max.ShouldBe(100);
    }

    [Fact]
    public void Single_sample_repeats_across_statistics()
    {
        LatencySummary summary = LatencyStatistics.Calculate([12.5]);

        summary.ShouldBe(new LatencySummary(12.5, 12.5, 12.5, 12.5));
    }

    [Fact]
    public void Empty_samples_are_rejected()
    {
        Should.Throw<ArgumentException>(() => LatencyStatistics.Calculate([]));
    }

    [Fact]
    public void Docker_timestamps_with_nanoseconds_parse()
    {
        DateTimeOffset parsed = DockerTimestampParser.Parse("2026-01-02T03:04:05.123456789Z");

        parsed.ShouldBe(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).AddTicks(1234567));
    }
}
