using Cleanuparr.StressTests.Summary;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class ComparisonReportSubsetTests
{
    [Fact]
    public async Task Lists_each_subset_as_its_own_table_when_one_root_holds_both()
    {
        string root = Path.Combine(Path.GetTempPath(), $"cleanuparr-compare-subset-{Guid.NewGuid():N}");
        string fullDir = Path.Combine(root, "all-features");
        string subsetDir = Path.Combine(root, "all-features (seeker+cfsync)");
        string outputFile = Path.Combine(root, "compare.md");
        Directory.CreateDirectory(fullDir);
        Directory.CreateDirectory(subsetDir);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(fullDir, "summary.json"),
                """{"scenario":"all-features","peakAnonBytes":20971520,"failures":[],"checks":[],"aggregates":{},"scenarioMetrics":{}}""");
            await File.WriteAllTextAsync(
                Path.Combine(subsetDir, "summary.json"),
                """{"scenario":"all-features (seeker+cfsync)","peakAnonBytes":10485760,"failures":[],"checks":[],"aggregates":{},"scenarioMetrics":{}}""");

            int exitCode = await CompareEntryPoint.RunAsync(["--output", outputFile, $"build-a={root}"]);

            exitCode.ShouldBe(0);
            string markdown = await File.ReadAllTextAsync(outputFile);
            string fullHeader = "## all-features\n";
            string subsetHeader = "## all-features (seeker+cfsync)\n";
            markdown.ShouldContain(fullHeader);
            markdown.ShouldContain(subsetHeader);

            int fullIndex = markdown.IndexOf(fullHeader, StringComparison.Ordinal);
            int subsetIndex = markdown.IndexOf(subsetHeader, StringComparison.Ordinal);
            subsetIndex.ShouldBeGreaterThan(fullIndex);
            string fullSection = markdown[fullIndex..subsetIndex];
            string subsetSection = markdown[subsetIndex..];
            fullSection.ShouldContain("20 MB");
            fullSection.ShouldNotContain("10 MB");
            subsetSection.ShouldContain("10 MB");
            subsetSection.ShouldNotContain("20 MB");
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
