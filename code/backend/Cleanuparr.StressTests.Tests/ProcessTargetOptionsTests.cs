using Cleanuparr.StressTests.Driver;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

[Collection("DriverOptions")]
public sealed class ProcessTargetOptionsTests
{
    [Fact]
    public void Default_app_url_uses_app_port_argument()
    {
        Dictionary<string, string?> previous = Snapshot();
        try
        {
            Environment.SetEnvironmentVariable("STRESS_APP_PORT", null);
            Environment.SetEnvironmentVariable("STRESS_APP_URL", null);
            DriverOptions options = DriverOptions.Parse(
                ["--scenario", "idle", "--output", "out", "--app-port", "5061"]).ShouldNotBeNull();

            options.AppPort.ShouldBe(5061);
            options.AppUrl.ShouldBe("http://localhost:5061");
        }
        finally
        {
            Restore(previous);
        }
    }

    [Fact]
    public void Process_app_environment_puts_logs_inside_the_temp_root()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"cleanuparr-process-test-{Guid.NewGuid():N}");
        DriverOptions options = DriverOptions.Parse(["--scenario", "idle", "--output", "out", "--app-port", "5062"]).ShouldNotBeNull();
        string logs = Path.Combine(tempRoot, "logs");

        Dictionary<string, string?> environment = ProcessStressTarget.BuildAppEnvironment(options, logs, Path.Combine(tempRoot, "config"));

        environment["CLEANUPARR_LOGS_PATH"].ShouldBe(logs);
        environment["CLEANUPARR_LOGS_PATH"]!.ShouldStartWith(tempRoot);
        environment["CLEANUPARR_CONFIG_PATH"].ShouldBe(Path.Combine(tempRoot, "config"));
        environment["PORT"].ShouldBe("5062");
        environment["TZ"].ShouldBe("UTC");
    }

    [Fact]
    public void Peak_reset_failure_uses_the_highest_sample()
    {
        const string status = "VmHWM:\t     500 kB\nVmRSS:\t     200 kB\n";

        ProcessMetricProbe.SelectPeak(kernelPeakReset: false, status, highestSampleBytes: 300 * 1024).ShouldBe(300 * 1024);
        ProcessMetricProbe.SelectPeak(kernelPeakReset: true, status, highestSampleBytes: 300 * 1024).ShouldBe(500 * 1024);
    }

    [Fact]
    public void Peak_reset_failure_without_a_sample_uses_the_current_memory()
    {
        const string status = "VmHWM:\t     500 kB\nVmRSS:\t     200 kB\n";

        ProcessMetricProbe.SelectPeak(kernelPeakReset: false, status, highestSampleBytes: 0).ShouldBe(200 * 1024);
    }

    [Fact]
    public void Missing_getconf_falls_back_to_100_clock_ticks()
    {
        ProcessMetricProbe.ReadClockTicks("cleanuparr-missing-getconf-command").ShouldBe(100);
    }

    private static Dictionary<string, string?> Snapshot()
    {
        return new Dictionary<string, string?>
        {
            ["STRESS_APP_PORT"] = Environment.GetEnvironmentVariable("STRESS_APP_PORT"),
            ["STRESS_APP_URL"] = Environment.GetEnvironmentVariable("STRESS_APP_URL"),
        };
    }

    private static void Restore(Dictionary<string, string?> values)
    {
        foreach (KeyValuePair<string, string?> pair in values)
        {
            Environment.SetEnvironmentVariable(pair.Key, pair.Value);
        }
    }
}
