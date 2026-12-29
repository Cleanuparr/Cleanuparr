using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Cleanuparr.StressTests.Driver;

public static class ContainerReportWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static async Task WriteAsync(
        string outputDir,
        ContainerStressReport report,
        IReadOnlyList<MemoryTimelinePoint> timeline)
    {
        Directory.CreateDirectory(outputDir);

        string summaryPath = Path.Combine(outputDir, "summary.json");
        await File.WriteAllTextAsync(summaryPath, JsonSerializer.Serialize(report, JsonOptions));

        StringBuilder csv = new();
        csv.AppendLine("run,timestamp_ms,current_bytes,anon_bytes,file_bytes");
        foreach (MemoryTimelinePoint point in timeline)
        {
            csv.Append(point.Run).Append(',').Append(point.TimestampMs).Append(',').Append(point.CurrentBytes).Append(',').Append(point.AnonBytes).Append(',').Append(point.FileBytes).Append('\n');
        }

        string timelinePath = Path.Combine(outputDir, "timeline.csv");
        await File.WriteAllTextAsync(timelinePath, csv.ToString());

        await Console.Out.WriteLineAsync($"scenario={report.Scenario} arr={report.ArrType} items={report.Items} episodes={report.EpisodesPerSeries} queue={report.QueueItems} repeat={report.Repeat} logLevel={report.LogLevel ?? "-"} target={report.Target ?? "-"}");
        if (report.MemoryMeasurement is not null)
        {
            await Console.Out.WriteLineAsync($"memory measurement: {report.MemoryMeasurement}");
        }

        await Console.Out.WriteLineAsync($"app size={FormatBytes(report.AppSizeBytes)} startup={FormatMs(report.StartupMs)} memory after 1 min={FormatBytes(report.MemoryAfterOneMinuteBytes)}");
        if (!string.IsNullOrWhiteSpace(report.SkipReason))
        {
            await Console.Out.WriteLineAsync($"skipped: {report.Scenario} | {report.SkipReason}");
        }
        foreach (StressRunMetrics run in report.Runs)
        {
            await Console.Out.WriteLineAsync($"run {run.Iteration}: app memory (anon): peak={Mb(run.PeakAnonBytes)} MB baseline={Mb(run.BaselineAnonBytes)} MB delta={Mb(run.PeakAnonBytes - run.BaselineAnonBytes)} MB | incl page cache: current peak={Mb(run.PeakCurrentBytes)} MB, file peak={Mb(run.PeakFileBytes)} MB | duration={run.DurationMs} ms");
            await Console.Out.WriteLineAsync($"run {run.Iteration}: cpu={run.CpuTimeMs} ms jobDuration={FormatNullable(run.JobDurationMs)} ms settledAnon={Mb(run.SettledAnonBytes)} MB settledCurrent={Mb(run.SettledCurrentBytes)} MB dbSizeBefore={FormatBytes(run.DatabaseSizeBeforeBytes)} dbSizeAfter={FormatBytes(run.DatabaseSizeAfterBytes)}");
        }

        foreach (KeyValuePair<string, MetricStatistics> pair in report.Aggregates.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            await Console.Out.WriteLineAsync($"aggregate {pair.Key}: min={FormatMetric(pair.Value.Min)} median={FormatMetric(pair.Value.Median)} max={FormatMetric(pair.Value.Max)}");
        }

        foreach (KeyValuePair<string, double> pair in report.ScenarioMetrics.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            await Console.Out.WriteLineAsync($"metric {pair.Key}: {FormatMetric(pair.Value)}");
        }

        if (report.JobDurationsMs is not null)
        {
            foreach (KeyValuePair<string, double> pair in report.JobDurationsMs.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                await Console.Out.WriteLineAsync($"job {pair.Key} duration: {FormatMetric(pair.Value)} ms");
            }
        }

        if (report.EventsTableCountsBefore is not null && report.EventsTableCountsAfter is not null)
        {
            foreach (string table in report.EventsTableCountsBefore.Keys.OrderBy(key => key, StringComparer.Ordinal))
            {
                long before = report.EventsTableCountsBefore[table];
                long after = report.EventsTableCountsAfter.GetValueOrDefault(table);
                await Console.Out.WriteLineAsync($"table {table}: before={before} after={after}");
            }
        }

        foreach (ScenarioCheck check in report.Checks)
        {
            await Console.Out.WriteLineAsync($"check {check.Name}: {(check.Passed ? "passed" : "FAILED")} {check.Detail}");
        }

        await Console.Out.WriteLineAsync($"reports written to {outputDir}");
    }

    private static long Mb(long bytes) => bytes / (1024 * 1024);

    private static string FormatNullable(long? value) => value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-";

    private static string FormatMs(double? milliseconds) => milliseconds is null
        ? "-"
        : $"{FormatMetric(milliseconds.Value)} ms";

    private static string FormatBytes(long? bytes) => bytes is null ? "-" : $"{Mb(bytes.Value)} MB ({bytes.Value} bytes)";

    private static string FormatMetric(double value) => Math.Round(value, 2, MidpointRounding.AwayFromZero).ToString(System.Globalization.CultureInfo.InvariantCulture);
}
