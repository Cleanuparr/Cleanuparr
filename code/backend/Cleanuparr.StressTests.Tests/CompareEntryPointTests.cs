using Cleanuparr.StressTests.Summary;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class CompareEntryPointTests
{
    [Fact]
    public async Task Writes_one_table_per_scenario_with_medians_missing_values_and_failed_checks()
    {
        string root = Path.Combine(Path.GetTempPath(), $"cleanuparr-compare-test-{Guid.NewGuid():N}");
        string buildA = Path.Combine(root, "a");
        string buildB = Path.Combine(root, "b");
        string outputFile = Path.Combine(root, "compare.md");
        Directory.CreateDirectory(Path.Combine(buildA, "idle"));
        Directory.CreateDirectory(Path.Combine(buildB, "api-pages"));
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(buildA, "idle", "summary.json"),
                """
                {
                  "scenario": "idle",
                  "repeat": 2,
                  "memoryAfterOneMinuteBytes": null,
                  "jobDurationMs": null,
                  "failures": [],
                  "checks": [{"name": "ok", "passed": true, "detail": ""}],
                  "aggregates": {
                    "peakAnonBytes": {"min": 10485760, "median": 20971520, "max": 31457280},
                    "settledAnonBytes": {"min": 8388608, "median": 9437184, "max": 10485760},
                    "cpuTimeMs": {"min": 100, "median": 150, "max": 200},
                    "durationMs": {"min": 1000, "median": 2000, "max": 3000},
                    "databaseSizeAfterBytes": {"min": 4194304, "median": 5242880, "max": 6291456}
                  },
                  "scenarioMetrics": {}
                }
                """);
            await File.WriteAllTextAsync(
                Path.Combine(buildB, "api-pages", "summary.json"),
                """
                {
                  "scenario": "api-pages",
                  "repeat": 1,
                  "failures": [],
                  "checks": [{"name": "api-jobs", "passed": false, "detail": "status 500"}],
                  "aggregates": {},
                  "scenarioMetrics": {
                    "apiRequests": 40,
                    "apiDurationMs": 2000,
                    "api.jobs.median": 12.5,
                    "api.jobs.p95": 30.0
                  }
                }
                """);

            int exitCode = await CompareEntryPoint.RunAsync(
                ["--output", outputFile, $"build-a={buildA}", $"build-b={buildB}"]);

            exitCode.ShouldBe(0);
            string markdown = await File.ReadAllTextAsync(outputFile);

            markdown.ShouldContain("## idle");
            markdown.ShouldContain("## api-pages");
            markdown.ShouldContain("| Metric | build-a | build-b |");
            markdown.ShouldContain("20 MB [10 MB, 30 MB]");
            markdown.ShouldContain("150 ms [100 ms, 200 ms]");
            markdown.ShouldContain("| Result | PASS | - |");
            markdown.ShouldContain("| Result | - | FAIL (1) |");
            markdown.ShouldContain("20 req/s");
            markdown.ShouldContain("| Latency jobs median | - | 12.5 ms |");
            markdown.ShouldContain("| Latency jobs p95 | - | 30 ms |");
            markdown.ShouldContain("| Peak memory | - | - |");
            markdown.ShouldContain("| Database size | 5 MB [4 MB, 6 MB] | - |");
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Invalid_arguments_return_usage_error()
    {
        (await CompareEntryPoint.RunAsync([])).ShouldBe(2);
        (await CompareEntryPoint.RunAsync(["--output", "out", "missing-equals"])).ShouldBe(2);
        (await CompareEntryPoint.RunAsync(["build-a=/tmp/a"])).ShouldBe(2);
    }

    private static void TryDelete(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            // temp directory cleanup is best effort
        }
    }
}
