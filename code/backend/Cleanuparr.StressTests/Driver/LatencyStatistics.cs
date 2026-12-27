namespace Cleanuparr.StressTests.Driver;

public static class LatencyStatistics
{
    public static LatencySummary Calculate(IReadOnlyList<double> samples)
    {
        if (samples.Count == 0)
        {
            throw new ArgumentException("at least one latency sample is required", nameof(samples));
        }

        List<double> sorted = samples.OrderBy(value => value).ToList();
        int p95Index = Math.Clamp((int)Math.Ceiling(0.95 * sorted.Count) - 1, 0, sorted.Count - 1);
        return new LatencySummary(
            sorted[0],
            Median(sorted),
            sorted[p95Index],
            sorted[^1]);
    }

    private static double Median(List<double> sorted)
    {
        int count = sorted.Count;
        if (count % 2 == 1)
        {
            return sorted[count / 2];
        }

        return (sorted[count / 2 - 1] + sorted[count / 2]) / 2.0;
    }
}
