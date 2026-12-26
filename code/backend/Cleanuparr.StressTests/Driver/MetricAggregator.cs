namespace Cleanuparr.StressTests.Driver;

public static class MetricAggregator
{
    public static IReadOnlyDictionary<string, MetricStatistics> Aggregate(IReadOnlyList<StressRunMetrics> runs)
    {
        Dictionary<string, List<double>> values = new();
        foreach (StressRunMetrics run in runs)
        {
            Add(values, "peakAnonBytes", run.PeakAnonBytes);
            Add(values, "baselineAnonBytes", run.BaselineAnonBytes);
            Add(values, "peakCurrentBytes", run.PeakCurrentBytes);
            Add(values, "peakFileBytes", run.PeakFileBytes);
            Add(values, "settledAnonBytes", run.SettledAnonBytes);
            Add(values, "settledCurrentBytes", run.SettledCurrentBytes);
            Add(values, "settledFileBytes", run.SettledFileBytes);
            Add(values, "durationMs", run.DurationMs);
            Add(values, "jobDurationMs", run.JobDurationMs);
            Add(values, "cpuTimeMs", run.CpuTimeMs);
            Add(values, "databaseSizeBeforeBytes", run.DatabaseSizeBeforeBytes);
            Add(values, "databaseSizeAfterBytes", run.DatabaseSizeAfterBytes);
        }

        Dictionary<string, MetricStatistics> result = new();
        foreach (KeyValuePair<string, List<double>> pair in values)
        {
            if (pair.Value.Count == 0)
            {
                continue;
            }

            List<double> sorted = pair.Value.OrderBy(v => v).ToList();
            result[pair.Key] = new MetricStatistics(sorted[0], Median(sorted), sorted[^1]);
        }

        return result;
    }

    private static void Add(Dictionary<string, List<double>> values, string name, long value)
    {
        if (!values.TryGetValue(name, out List<double>? list))
        {
            list = [];
            values[name] = list;
        }

        list.Add(value);
    }

    private static void Add(Dictionary<string, List<double>> values, string name, long? value)
    {
        if (value is not null)
        {
            Add(values, name, value.Value);
        }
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
