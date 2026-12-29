using Cleanuparr.StressTests.Summary;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

[Collection("DriverOptions")]
public sealed class ComparisonMeasurementTests
{
    [Fact]
    public async Task Unmeasured_memory_cpu_and_duration_show_dash_while_real_zeros_stay()
    {
        string root = Path.Combine(Path.GetTempPath(), $"cleanuparr-compare-measure-{Guid.NewGuid():N}");
        string skippedDir = Path.Combine(root, "skipped");
        string zerosDir = Path.Combine(root, "zeros");
        string apiDir = Path.Combine(root, "api-pages");
        string outputFile = Path.Combine(root, "compare.md");
        Directory.CreateDirectory(skippedDir);
        Directory.CreateDirectory(zerosDir);
        Directory.CreateDirectory(apiDir);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(skippedDir, "summary.json"),
                """{"scenario":"skipped","skipReason":"no queue check","failures":[],"checks":[],"aggregates":{},"scenarioMetrics":{}}""");
            await File.WriteAllTextAsync(
                Path.Combine(zerosDir, "summary.json"),
                """
                {"scenario":"zeros","peakAnonBytes":0,"settledAnonBytes":0,"cpuTimeMs":0,"durationMs":0,
                 "failures":[],"checks":[],"aggregates":{},"scenarioMetrics":{}}
                """);
            await File.WriteAllTextAsync(
                Path.Combine(apiDir, "summary.json"),
                """
                {"scenario":"api-pages","failures":[],"checks":[],"aggregates":{},
                 "scenarioMetrics":{"apiRequests":10,"apiCpuTimeMs":123,"apiDurationMs":2000}}
                """);

            await CompareEntryPoint.RunAsync(["--output", outputFile, $"build={root}"]);

            string markdown = await File.ReadAllTextAsync(outputFile);
            string skipped = Section(markdown, "## skipped");
            skipped.ShouldContain("| Peak memory | - |");
            skipped.ShouldContain("| Settled memory | - |");
            skipped.ShouldContain("| CPU time | - |");
            skipped.ShouldContain("| Duration | - |");

            string zeros = Section(markdown, "## zeros");
            zeros.ShouldContain("| Peak memory | 0 MB |");
            zeros.ShouldContain("| Settled memory | 0 MB |");
            zeros.ShouldContain("| CPU time | 0 ms |");
            zeros.ShouldContain("| Duration | 0 ms |");

            string api = Section(markdown, "## api-pages");
            api.ShouldContain("| Peak memory | - |");
            api.ShouldContain("| CPU time | 123 ms |");
            api.ShouldContain("| Duration | 2000 ms |");
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void Skipped_report_serializes_unmeasured_values_as_null()
    {
        Cleanuparr.StressTests.Driver.ContainerStressReport report = new(
            "skipped",
            "sonarr",
            1,
            1,
            1,
            42,
            1,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            DateTimeOffset.UnixEpoch,
            [],
            new Dictionary<string, Cleanuparr.StressTests.Driver.MetricStatistics>(),
            new Dictionary<string, double>(),
            [],
            [],
            "reason");
        string json = System.Text.Json.JsonSerializer.Serialize(
            report,
            new System.Text.Json.JsonSerializerOptions
            {
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
            });

        json.ShouldContain("\"peakAnonBytes\":null");
        json.ShouldContain("\"cpuTimeMs\":null");
        json.ShouldContain("\"durationMs\":null");
    }


    [Fact]
    public void Report_without_runs_records_unmeasured_headlines_as_null_and_keeps_real_zeros()
    {
        Cleanuparr.StressTests.Driver.DriverOptions options = Cleanuparr.StressTests.Driver.DriverOptions.Parse(
            ["--scenario", "idle", "--output", "out"]).ShouldNotBeNull();
        Cleanuparr.StressTests.Driver.ScenarioDescriptor scenario = Cleanuparr.StressTests.Driver.ScenarioDescriptor.Resolve("idle");
        FakeTarget target = new();

        Cleanuparr.StressTests.Driver.ContainerStressReport empty = Cleanuparr.StressTests.Driver.StressDriver.BuildReport(
            options,
            target,
            "Information",
            scenario,
            [],
            DateTimeOffset.UnixEpoch,
            new Dictionary<string, double>(),
            [],
            [],
            null,
            new Dictionary<string, double>(),
            new Dictionary<string, long>(),
            new Dictionary<string, long>(),
            null,
            null,
            null);
        empty.PeakAnonBytes.ShouldBeNull();
        empty.SettledAnonBytes.ShouldBeNull();
        empty.CpuTimeMs.ShouldBeNull();
        empty.DurationMs.ShouldBeNull();

        Cleanuparr.StressTests.Driver.StressRunMetrics zeroRun = new(
            1,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            null,
            0,
            null,
            null,
            DateTimeOffset.UnixEpoch);
        Cleanuparr.StressTests.Driver.ContainerStressReport measuredZero = Cleanuparr.StressTests.Driver.StressDriver.BuildReport(
            options,
            target,
            "Information",
            scenario,
            [zeroRun],
            DateTimeOffset.UnixEpoch,
            new Dictionary<string, double>(),
            [],
            [],
            null,
            new Dictionary<string, double>(),
            new Dictionary<string, long>(),
            new Dictionary<string, long>(),
            null,
            null,
            null);
        measuredZero.PeakAnonBytes.ShouldBe(0);
        measuredZero.CpuTimeMs.ShouldBe(0);
        measuredZero.DurationMs.ShouldBe(0);
    }

    private sealed class FakeTarget : Cleanuparr.StressTests.Driver.IStressTarget
    {
        public string Name => "fake";

        public string MemoryMeasurement => "fake";

        public string DataRoot => "/tmp";

        public Task StartAsync() => Task.CompletedTask;

        public Task StopAsync() => Task.CompletedTask;

        public Task<DateTimeOffset> RestartAsync() => Task.FromResult(DateTimeOffset.UnixEpoch);

        public Task<DateTimeOffset> ReadStartedAtAsync() => Task.FromResult(DateTimeOffset.UnixEpoch);

        public Task<long?> ReadAppSizeBytesAsync() => Task.FromResult<long?>(null);

        public Task<string?> TryReadRevisionAsync() => Task.FromResult<string?>(null);

        public Task ResetPeakAsync() => Task.CompletedTask;

        public Task<long> ReadAnonBytesAsync() => Task.FromResult(0L);

        public Task<long> ReadCurrentBytesAsync() => Task.FromResult(0L);

        public Task<long> ReadFileBytesAsync() => Task.FromResult(0L);

        public Task<long> ReadCpuUsageUsecAsync() => Task.FromResult(0L);

        public Task<long?> ReadPeakMemoryBytesAsync() => Task.FromResult<long?>(null);

        public Task<Cleanuparr.StressTests.Driver.MemoryTimelinePoint> SampleOnceAsync(System.Diagnostics.Stopwatch clock)
        {
            return Task.FromResult(new Cleanuparr.StressTests.Driver.MemoryTimelinePoint(0, 0, 0, 0));
        }

        public Task<long?> ReadSqliteDatabaseSizeBytesAsync() => Task.FromResult<long?>(null);

        public Task<IReadOnlyList<string?[]>> QuerySqliteAsync(string sql, IReadOnlyList<object?> parameters)
        {
            return Task.FromResult<IReadOnlyList<string?[]>>([]);
        }

        public Task RunFilesHelperAsync(Cleanuparr.StressTests.Files.FilesOptions files) => Task.CompletedTask;

        public Task<IReadOnlyDictionary<string, long>> CountFilesAsync(IReadOnlyList<string> paths)
        {
            return Task.FromResult<IReadOnlyDictionary<string, long>>(new Dictionary<string, long>());
        }
    }

    private static string Section(string markdown, string header)
    {
        int start = markdown.IndexOf(header, StringComparison.Ordinal);
        start.ShouldBeGreaterThanOrEqualTo(0);
        int next = markdown.IndexOf("\n## ", start + header.Length, StringComparison.Ordinal);
        return next < 0 ? markdown[start..] : markdown[start..next];
    }

    private static void TryDelete(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
