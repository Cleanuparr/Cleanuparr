using Cleanuparr.StressTests.Driver;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

[Collection("DriverOptions")]
public sealed class DriverOptionExtensionsTests
{
    private static readonly string[] NewEnvVars =
    [
        "STRESS_ARR_INSTANCES",
        "STRESS_CLIENT_INSTANCES",
        "STRESS_BLOCKLIST_PATTERNS",
        "STRESS_DISK_ENTRIES",
        "STRESS_LOG_LEVEL",
        "STRESS_IDLE_SECONDS",
        "STRESS_LONG_RUN_MINUTES",
        "STRESS_MOCK_PORT",
        "STRESS_PUID",
        "STRESS_PGID",
        "STRESS_MOCK_IMAGE",
        "STRESS_MOCK_ADMIN_URL",
        "STRESS_FEATURES",
    ];

    [Fact]
    public void New_options_parse_from_cli_arguments()
    {
        DriverOptions? options = DriverOptions.Parse(
        [
            "--scenario", "idle",
            "--output", "out",
            "--arr-instances", "3",
            "--client-instances", "2",
            "--blocklist-patterns", "1234",
            "--disk-entries", "777",
            "--log-level", "debug",
            "--idle-seconds", "9",
            "--long-run-minutes", "7",
            "--mock-admin-url", "http://localhost:9999",
            "--mock-image", "custom-mock",
            "--puid", "1001",
            "--pgid", "1002",
        ]);

        options.ShouldNotBeNull();
        options.ArrInstances.ShouldBe(3);
        options.ClientInstances.ShouldBe(2);
        options.BlocklistPatterns.ShouldBe(1234);
        options.DiskEntries.ShouldBe(777);
        options.LogLevel.ShouldBe("Debug");
        options.IdleSeconds.ShouldBe(9);
        options.LongRunMinutes.ShouldBe(7);
        options.MockAdminUrl.ShouldBe("http://localhost:9999");
        options.MockImage.ShouldBe("custom-mock");
        options.Puid.ShouldBe(1001);
        options.Pgid.ShouldBe(1002);
    }

    [Fact]
    public void New_options_have_defaults_and_disk_entries_default_to_a_quarter_more_than_the_torrent_files()
    {
        Dictionary<string, string?> previous = SnapshotEnvironment();
        try
        {
            foreach (string name in NewEnvVars)
            {
                Environment.SetEnvironmentVariable(name, null);
            }

            DriverOptions? options = DriverOptions.Parse(
                ["--scenario", "idle", "--output", "out", "--torrents", "37", "--files-per-torrent", "8"]);

            options.ShouldNotBeNull();
            options.ArrInstances.ShouldBe(1);
            options.ClientInstances.ShouldBe(1);
            options.BlocklistPatterns.ShouldBe(5000);
            options.DiskEntries.ShouldBe(370);
            options.LogLevel.ShouldBe("Information");
            options.IdleSeconds.ShouldBe(120);
            options.LongRunMinutes.ShouldBe(60);
            options.Puid.ShouldBe(1000);
            options.Pgid.ShouldBe(1000);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public void Invalid_new_options_are_usage_errors()
    {
        DriverOptions.Parse(["--scenario", "idle", "--output", "out", "--arr-instances", "0"]).ShouldBeNull();
        DriverOptions.Parse(["--scenario", "idle", "--output", "out", "--client-instances", "0"]).ShouldBeNull();
        DriverOptions.Parse(["--scenario", "idle", "--output", "out", "--blocklist-patterns", "0"]).ShouldBeNull();
        DriverOptions.Parse(["--scenario", "idle", "--output", "out", "--disk-entries", "0"]).ShouldBeNull();
        DriverOptions.Parse(["--scenario", "idle", "--output", "out", "--idle-seconds", "0"]).ShouldBeNull();
        DriverOptions.Parse(["--scenario", "idle", "--output", "out", "--long-run-minutes", "0"]).ShouldBeNull();
        DriverOptions.Parse(["--scenario", "idle", "--output", "out", "--log-level", "Loud"]).ShouldBeNull();
    }


    [Fact]
    public void New_options_parse_from_environment_variables()
    {
        Dictionary<string, string?> previous = SnapshotEnvironment();
        try
        {
            Environment.SetEnvironmentVariable("STRESS_ARR_INSTANCES", "4");
            Environment.SetEnvironmentVariable("STRESS_CLIENT_INSTANCES", "2");
            Environment.SetEnvironmentVariable("STRESS_BLOCKLIST_PATTERNS", "250");
            Environment.SetEnvironmentVariable("STRESS_DISK_ENTRIES", "333");
            Environment.SetEnvironmentVariable("STRESS_LOG_LEVEL", "warning");
            Environment.SetEnvironmentVariable("STRESS_IDLE_SECONDS", "15");
            Environment.SetEnvironmentVariable("STRESS_LONG_RUN_MINUTES", "3");
            Environment.SetEnvironmentVariable("STRESS_MOCK_PORT", "9555");
            Environment.SetEnvironmentVariable("STRESS_PUID", "2000");
            Environment.SetEnvironmentVariable("STRESS_PGID", "2001");
            Environment.SetEnvironmentVariable("STRESS_MOCK_IMAGE", "env-mock");

            DriverOptions? options = DriverOptions.Parse(["--scenario", "idle", "--output", "out"]);

            options.ShouldNotBeNull();
            options.ArrInstances.ShouldBe(4);
            options.ClientInstances.ShouldBe(2);
            options.BlocklistPatterns.ShouldBe(250);
            options.DiskEntries.ShouldBe(333);
            options.LogLevel.ShouldBe("Warning");
            options.IdleSeconds.ShouldBe(15);
            options.LongRunMinutes.ShouldBe(3);
            options.MockAdminUrl.ShouldBe("http://localhost:9555");
            options.Puid.ShouldBe(2000);
            options.Pgid.ShouldBe(2001);
            options.MockImage.ShouldBe("env-mock");
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    private static Dictionary<string, string?> SnapshotEnvironment()
    {
        Dictionary<string, string?> values = new();
        foreach (string name in NewEnvVars)
        {
            values[name] = Environment.GetEnvironmentVariable(name);
        }

        return values;
    }

    private static void RestoreEnvironment(Dictionary<string, string?> values)
    {
        foreach (KeyValuePair<string, string?> pair in values)
        {
            Environment.SetEnvironmentVariable(pair.Key, pair.Value);
        }
    }
}
