using System.Diagnostics;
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

        Console.WriteLine($"scenario={report.Scenario} arr={report.ArrType} items={report.Items} episodes={report.EpisodesPerSeries} queue={report.QueueItems}");
        Console.WriteLine($"app memory (anon): peak={Mb(report.PeakAnonBytes)} MB baseline={Mb(report.BaselineAnonBytes)} MB delta={Mb(report.PeakAnonBytes - report.BaselineAnonBytes)} MB | incl page cache: current peak={Mb(report.PeakCurrentBytes)} MB, file peak={Mb(report.PeakFileBytes)} MB | duration={report.DurationMs} ms");
        Console.WriteLine($"cpu={report.CpuTimeMs} ms jobDuration={FormatNullable(report.JobDurationMs)} ms settledAnon={Mb(report.SettledAnonBytes)} MB dbSizeBefore={FormatBytes(report.DatabaseSizeBeforeBytes)} dbSizeAfter={FormatBytes(report.DatabaseSizeAfterBytes)}");
        Console.WriteLine($"reports written to {outputDir}");
    }

    public static string? TryReadGitSha()
    {
        try
        {
            ProcessStartInfo psi = new()
            {
                FileName = "git",
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("rev-parse");
            psi.ArgumentList.Add("HEAD");

            using Process process = Process.Start(psi)!;
            string sha = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit();
            return process.ExitCode == 0 ? sha : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static long Mb(long bytes) => bytes / (1024 * 1024);

    private static string FormatNullable(long? value) => value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-";

    private static string FormatBytes(long? bytes) => bytes is null ? "-" : $"{Mb(bytes.Value)} MB ({bytes.Value} bytes)";

    private static string FormatMetric(double value) => Math.Round(value, 2, MidpointRounding.AwayFromZero).ToString(System.Globalization.CultureInfo.InvariantCulture);
}
