using System.Globalization;
using Cleanuparr.StressTests.Driver;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

[Collection("DriverOptions")]
public sealed class ProcessMockEnvironmentTests
{
    [Fact]
    public void Maps_every_mock_setting_from_resolved_driver_options()
    {
        string? previousMutate = Environment.GetEnvironmentVariable("STRESS_MUTATE_MOCK");
        try
        {
            Environment.SetEnvironmentVariable("STRESS_MUTATE_MOCK", "1");
            DriverOptions options = DriverOptions.Parse(
            [
                "--scenario", "seeker-sonarr",
                "--output", "out",
                "--library", "small",
                "--torrents", "7",
                "--files-per-torrent", "3",
                "--episodes-per-series", "20",
                "--queue-items", "5",
                "--client", "transmission",
                "--seed", "9",
                "--arr-instances", "2",
                "--client-instances", "3",
                "--blocklist-patterns", "11",
                "--blocked-file-share", "0.4",
            ]).ShouldNotBeNull();

            Dictionary<string, string?> environment = ProcessMockEnvironment.Build(options, 9222);

            environment["STRESS_MOCK_PORT"].ShouldBe("9222");
            environment["STRESS_CLIENT"].ShouldBe("Transmission");
            environment["STRESS_SEED"].ShouldBe("9");
            environment["STRESS_ARR_INSTANCES"].ShouldBe("2");
            environment["STRESS_CLIENT_INSTANCES"].ShouldBe("3");
            environment["STRESS_BLOCKLIST_PATTERNS"].ShouldBe("11");
            environment["STRESS_ITEMS_TORRENTS"].ShouldBe("7");
            environment["STRESS_ITEMS_TORRENT_FILES"].ShouldBe("3");
            environment["STRESS_ITEMS_SERIES"].ShouldBe("125");
            environment["STRESS_ITEMS_MOVIES"].ShouldBe("500");
            environment["STRESS_ITEMS_EPISODES"].ShouldBe("20");
            environment["STRESS_ITEMS_QUEUE"].ShouldBe("5");
            environment["STRESS_BLOCKED_FILE_SHARE"].ShouldBe(0.4.ToString(CultureInfo.InvariantCulture));
            environment["STRESS_MUTATE_MOCK"].ShouldBe("1");
        }
        finally
        {
            Environment.SetEnvironmentVariable("STRESS_MUTATE_MOCK", previousMutate);
        }
    }

    [Fact]
    public void Leaves_mutation_unset_when_disabled()
    {
        string? previousMutate = Environment.GetEnvironmentVariable("STRESS_MUTATE_MOCK");
        try
        {
            Environment.SetEnvironmentVariable("STRESS_MUTATE_MOCK", null);
            DriverOptions options = DriverOptions.Parse(["--scenario", "idle", "--output", "out"]).ShouldNotBeNull();

            ProcessMockEnvironment.Build(options, 9100)["STRESS_MUTATE_MOCK"].ShouldBeNull();
        }
        finally
        {
            Environment.SetEnvironmentVariable("STRESS_MUTATE_MOCK", previousMutate);
        }
    }
}
