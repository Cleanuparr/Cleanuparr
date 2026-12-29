using Cleanuparr.StressTests.Seeder;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

[Collection("DriverOptions")]
public sealed class SeederDeterminismTests
{
    [Fact]
    public async Task Same_seed_and_now_produce_identical_rows()
    {
        string root = Path.Combine(Path.GetTempPath(), $"cleanuparr-seed-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            Environment.SetEnvironmentVariable("CLEANUPARR_CONFIG_PATH", root);
            string firstDir = Path.Combine(root, "first");
            string secondDir = Path.Combine(root, "second");
            SeederOptions first = CreateOptions(firstDir, seed: 99);
            SeederOptions second = CreateOptions(secondDir, seed: 99);

            SeederExecutionResult firstResult = await SeederRunner.ExecuteAsync(first, TextWriter.Null);
            SeederExecutionResult secondResult = await SeederRunner.ExecuteAsync(second, TextWriter.Null);

            firstResult.Success.ShouldBeTrue(firstResult.Error);
            secondResult.Success.ShouldBeTrue(secondResult.Error);
            firstResult.Verification.Count.ShouldBe(9);
            Format(firstResult.Verification).ShouldBe(Format(secondResult.Verification));

            SeederOptions different = CreateOptions(Path.Combine(root, "different"), seed: 100);
            SeederExecutionResult differentResult = await SeederRunner.ExecuteAsync(different, TextWriter.Null);
            differentResult.Success.ShouldBeTrue(differentResult.Error);
            Format(differentResult.Verification).ShouldNotBe(Format(firstResult.Verification));
        }
        finally
        {
            Environment.SetEnvironmentVariable("CLEANUPARR_CONFIG_PATH", null);
            TryDelete(root);
        }
    }

    private static SeederOptions CreateOptions(string configDir, int seed)
    {
        SeederOptions? options = SeederOptions.Parse(
        [
            "--config", configDir,
            "--db", "sqlite",
            "--preset", "small",
            "--seed", seed.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--now", "2026-01-01T00:00:00Z",
            "--items-events", "120",
            "--items-manual-events", "12",
            "--items-strikes", "30",
            "--items-download-items", "25",
            "--items-job-runs", "40",
            "--items-seeker-history", "20",
            "--items-seeker-cycles", "8",
            "--items-cf-entries", "15",
            "--items-cf-history", "18",
        ]);
        options.ShouldNotBeNull();
        return options;
    }

    private static string Format(IReadOnlyList<TableVerification> tables)
    {
        return string.Join('\n', tables.Select(table => $"{table.Table}|{table.Count}|{table.Checksum}"));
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
