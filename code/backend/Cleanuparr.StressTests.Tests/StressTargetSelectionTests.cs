using Cleanuparr.StressTests.Driver;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

[Collection("DriverOptions")]
public sealed class StressTargetSelectionTests
{
    private static readonly string[] EnvNames =
    [
        "STRESS_TARGET",
        "STRESS_APP_BINARY",
        "STRESS_APP_PORT",
        "STRESS_MOCK_PORT",
        "STRESS_APP_URL",
        "STRESS_MOCK_URL",
        "STRESS_MOCK_ADMIN_URL",
        "STRESS_CONFIG_DIR",
    ];

    [Theory]
    [InlineData(null, StressTargetKind.Container)]
    [InlineData("", StressTargetKind.Container)]
    [InlineData("container", StressTargetKind.Container)]
    [InlineData("PROCESS", StressTargetKind.Process)]
    [InlineData(" process ", StressTargetKind.Process)]
    public void Parses_known_targets(string? raw, StressTargetKind expected)
    {
        StressTargetKindParser.TryParse(raw, out StressTargetKind kind).ShouldBeTrue();
        kind.ShouldBe(expected);
    }

    [Fact]
    public void Rejects_unknown_targets()
    {
        StressTargetKindParser.TryParse("gpu", out StressTargetKind kind).ShouldBeFalse();
        kind.ShouldBe(StressTargetKind.Container);
    }

    [Fact]
    public void Driver_defaults_to_container()
    {
        Dictionary<string, string?> previous = SnapshotEnvironment();
        try
        {
            foreach (string name in EnvNames)
            {
                Environment.SetEnvironmentVariable(name, null);
            }

            DriverOptions? options = DriverOptions.Parse(["--scenario", "idle", "--output", "out"]);

            options.ShouldNotBeNull();
            options.Target.ShouldBe(StressTargetKind.Container);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public void Driver_selects_process_from_environment_and_requires_binary()
    {
        Dictionary<string, string?> previous = SnapshotEnvironment();
        string binary = Path.Combine(Path.GetTempPath(), $"cleanuparr-fake-app-{Guid.NewGuid():N}");
        try
        {
            foreach (string name in EnvNames)
            {
                Environment.SetEnvironmentVariable(name, null);
            }

            File.WriteAllText(binary, "fake");
            Environment.SetEnvironmentVariable("STRESS_TARGET", "process");
            Environment.SetEnvironmentVariable("STRESS_APP_BINARY", binary);

            DriverOptions? options = DriverOptions.Parse(
                ["--scenario", "idle", "--output", "out", "--app-url", "http://localhost:5060"]);

            options.ShouldNotBeNull();
            options.Target.ShouldBe(StressTargetKind.Process);
            options.AppBinary.ShouldBe(binary);
            options.AppPort.ShouldBe(5060);
            options.MockUrl.ShouldStartWith("http://localhost:");

            Environment.SetEnvironmentVariable("STRESS_APP_BINARY", null);
            DriverOptions.Parse(["--scenario", "idle", "--output", "out"]).ShouldBeNull();
        }
        finally
        {
            RestoreEnvironment(previous);
            if (File.Exists(binary))
            {
                File.Delete(binary);
            }
        }
    }

    [Fact]
    public void Driver_rejects_unknown_target_argument()
    {
        DriverOptions.Parse(["--scenario", "idle", "--output", "out", "--target", "gpu"]).ShouldBeNull();
    }

    private static Dictionary<string, string?> SnapshotEnvironment()
    {
        Dictionary<string, string?> values = new();
        foreach (string name in EnvNames)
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
