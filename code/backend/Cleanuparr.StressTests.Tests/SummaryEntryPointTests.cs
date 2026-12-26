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
