using Cleanuparr.StressTests.Seeder;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

[Collection("DriverOptions")]
public sealed class SeederValidationTests
{
    [Theory]
    [InlineData("download-items")]
    [InlineData("job-runs")]
    public async Task Strikes_without_parent_rows_are_rejected_before_writing(string zeroTable)
    {
        string root = Path.Combine(Path.GetTempPath(), $"cleanuparr-validation-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            string configDir = Path.Combine(root, "config");
            SeederOptions options = CreateStrikeOptions(configDir, zeroTable, force: false, verify: false);

            SeederExecutionResult result = await SeederRunner.ExecuteAsync(options, TextWriter.Null);

            result.Success.ShouldBeFalse();
            result.Error.ShouldNotBeNull();
            result.Error.ShouldContain("strikes");

            SeederOptions verifyOptions = CreateStrikeOptions(configDir, zeroTable, force: false, verify: true);
            SeederExecutionResult verified = await SeederRunner.ExecuteAsync(verifyOptions, TextWriter.Null);
            verified.Success.ShouldBeTrue(verified.Error);
            verified.Verification.ShouldAllBe(table => table.Count == 0);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Existing_rows_in_any_seeded_table_block_reseeding_unless_forced()
    {
        string root = Path.Combine(Path.GetTempPath(), $"cleanuparr-guard-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            string configDir = Path.Combine(root, "config");
            SeederExecutionResult first = await SeederRunner.ExecuteAsync(
                CreateJobRunOptions(configDir, seed: 42, force: false),
                TextWriter.Null);
            SeederExecutionResult second = await SeederRunner.ExecuteAsync(
                CreateJobRunOptions(configDir, seed: 43, force: false),
                TextWriter.Null);
            SeederExecutionResult forced = await SeederRunner.ExecuteAsync(
                CreateJobRunOptions(configDir, seed: 43, force: true),
                TextWriter.Null);

            first.Success.ShouldBeTrue(first.Error);
            second.Success.ShouldBeFalse();
            second.Error.ShouldNotBeNull();
            second.Error.ShouldContain("already holds");
            forced.Success.ShouldBeTrue(forced.Error);
            forced.Verification.Single(table => table.Table == "job_runs").Count.ShouldBe(1);
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static SeederOptions CreateStrikeOptions(string configDir, string zeroTable, bool force, bool verify)
    {
        List<string> args =
        [
            "--config", configDir,
            "--db", "sqlite",
            "--preset", "small",
            "--seed", "42",
            "--now", "2026-01-01T00:00:00Z",
            "--items-events", "0",
            "--items-manual-events", "0",
            "--items-strikes", "5",
            "--items-download-items", zeroTable == "download-items" ? "0" : "5",
            "--items-job-runs", zeroTable == "job-runs" ? "0" : "5",
            "--items-seeker-history", "0",
            "--items-seeker-cycles", "0",
            "--items-cf-entries", "0",
            "--items-cf-history", "0",
        ];
        AddRunFlags(args, force, verify);
        SeederOptions? options = SeederOptions.Parse(args.ToArray());
        options.ShouldNotBeNull();
        return options;
    }

    private static SeederOptions CreateJobRunOptions(string configDir, int seed, bool force)
    {
        List<string> args =
        [
            "--config", configDir,
            "--db", "sqlite",
            "--preset", "small",
            "--seed", seed.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--now", "2026-01-01T00:00:00Z",
            "--items-events", "0",
            "--items-manual-events", "0",
            "--items-strikes", "0",
            "--items-download-items", "0",
            "--items-job-runs", "1",
            "--items-seeker-history", "0",
            "--items-seeker-cycles", "0",
            "--items-cf-entries", "0",
            "--items-cf-history", "0",
        ];
        AddRunFlags(args, force, verify: false);
        SeederOptions? options = SeederOptions.Parse(args.ToArray());
        options.ShouldNotBeNull();
        return options;
    }

    private static void AddRunFlags(List<string> args, bool force, bool verify)
    {
        if (force)
        {
            args.Add("--force");
        }

        if (verify)
        {
            args.Add("--verify");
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
