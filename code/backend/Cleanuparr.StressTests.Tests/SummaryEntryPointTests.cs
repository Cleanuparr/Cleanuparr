using Cleanuparr.StressTests.Summary;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class SummaryEntryPointTests
{
    [Fact]
    public async Task Prints_one_table_and_fails_when_a_report_is_missing()
    {
        string root = Path.Combine(Path.GetTempPath(), $"cleanuparr-summary-test-{Guid.NewGuid():N}");
        string scenarioDir = Path.Combine(root, "startup");
        Directory.CreateDirectory(scenarioDir);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(scenarioDir, "summary.json"),
                """{"failures":[],"checks":[{"name":"ok","passed":true,"detail":""}],"scenarioMetrics":{"startupMs":123.5},"aggregates":{}}""");

            StringWriter output = new();
            int exitCode = await SummaryEntryPoint.RunAsync(["--root", root, "startup", "event-cleanup"], output);

            exitCode.ShouldBe(1);
            string table = output.ToString();
            table.ShouldContain("Scenario");
            table.ShouldContain("startup");
            table.ShouldContain("PASS");
            table.ShouldContain("startupMs=123.5");
            table.ShouldContain("event-cleanup");
            table.ShouldContain("FAIL");
            table.ShouldContain("summary.json missing");
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Returns_zero_when_all_reports_passed()
    {
        string root = Path.Combine(Path.GetTempPath(), $"cleanuparr-summary-test-{Guid.NewGuid():N}");
        string scenarioDir = Path.Combine(root, "api-pages");
        Directory.CreateDirectory(scenarioDir);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(scenarioDir, "summary.json"),
                """{"failures":[],"checks":[],"scenarioMetrics":{"api.jobs.p95":12.5,"api.events.p95":30.0},"aggregates":{}}""");

            StringWriter output = new();
            int exitCode = await SummaryEntryPoint.RunAsync(["--root", root, "api-pages"], output);

            exitCode.ShouldBe(0);
            output.ToString().ShouldContain("api.events.p95=30ms");
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Damaged_summary_gives_a_failed_row_and_other_rows_still_print()
    {
        string root = Path.Combine(Path.GetTempPath(), $"cleanuparr-summary-test-{Guid.NewGuid():N}");
        string startupDir = Path.Combine(root, "startup");
        string brokenDir = Path.Combine(root, "event-cleanup");
        Directory.CreateDirectory(startupDir);
        Directory.CreateDirectory(brokenDir);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(startupDir, "summary.json"),
                """{"failures":[],"checks":[],"scenarioMetrics":{"startupMs":10.0},"aggregates":{}}""");
            await File.WriteAllTextAsync(Path.Combine(brokenDir, "summary.json"), """{"failures":[""");
            StringWriter output = new();

            int exitCode = await SummaryEntryPoint.RunAsync(["--root", root, "startup", "event-cleanup"], output);

            exitCode.ShouldBe(1);
            string table = output.ToString();
            table.ShouldContain("startup");
            table.ShouldContain("PASS");
            table.ShouldContain("event-cleanup");
            table.ShouldContain("FAIL");
            table.ShouldContain("summary.json invalid");
        }
        finally
        {
            TryDelete(root);
        }
    }


    [Fact]
    public async Task Skipped_and_normal_rows_use_the_scenario_name_from_the_report()
    {
        string root = Path.Combine(Path.GetTempPath(), $"cleanuparr-summary-names-{Guid.NewGuid():N}");
        string normalDir = Path.Combine(root, "dir-normal");
        string skippedDir = Path.Combine(root, "dir-skipped");
        Directory.CreateDirectory(normalDir);
        Directory.CreateDirectory(skippedDir);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(normalDir, "summary.json"),
                """{"scenario":"all-features (seeker+cfsync)","failures":[],"checks":[],"scenarioMetrics":{},"aggregates":{}}""");
            await File.WriteAllTextAsync(
                Path.Combine(skippedDir, "summary.json"),
                """{"scenario":"all-features (download-cleaner)","skipReason":"no seeding rules","failures":[],"checks":[],"scenarioMetrics":{},"aggregates":{}}""");

            StringWriter output = new();
            int exitCode = await SummaryEntryPoint.RunAsync(["--root", root, "dir-normal", "dir-skipped"], output);

            exitCode.ShouldBe(0);
            string table = output.ToString();
            table.ShouldContain("all-features (seeker+cfsync)");
            table.ShouldContain("all-features (download-cleaner)");
            table.ShouldNotContain("dir-normal");
            table.ShouldNotContain("dir-skipped");
        }
        finally
        {
            TryDelete(root);
        }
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
