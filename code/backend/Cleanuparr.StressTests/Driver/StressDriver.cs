using System.Diagnostics;

namespace Cleanuparr.StressTests.Driver;

public static class StressDriver
{
    private const int NoStartGraceSeconds = 30;

    public static async Task<int> RunAsync(string[] args)
    {
        DriverOptions? options = DriverOptions.Parse(args);
        if (options is null)
        {
            return 2;
        }

        ScenarioDescriptor scenario = ScenarioDescriptor.Resolve(options.Scenario);

        using HttpClient http = new() { BaseAddress = new Uri(options.AppUrl), Timeout = TimeSpan.FromMinutes(30) };
        AppApiClient api = new(http);
        DockerMemoryProbe probe = new(options.AppContainer);

        Console.WriteLine($"waiting for app at {options.AppUrl}");
        await api.WaitForHealthAsync(TimeSpan.FromMinutes(3));

        await api.EnsureAdminAsync(options.AdminUser, options.AdminPass);
        await api.LoginAsync(options.AdminUser, options.AdminPass);

        Guid instanceId = await api.CreateArrInstanceAsync(
            scenario.ArrType, "stress", options.MockUrl, "stress-api-key", 3f);

        object seekerRequest = new
        {
            searchEnabled = true,
            searchInterval = 2,
            proactiveSearchEnabled = scenario.UseCustomFormatScore,
            selectionStrategy = "BalancedWeighted",
            useRoundRobin = true,
            postReleaseGraceHours = 0,
            instances = new[]
            {
                new
                {
                    arrInstanceId = instanceId,
                    enabled = true,
                    skipTags = Array.Empty<string>(),
                    activeDownloadLimit = 100000,
                    minCycleTimeDays = 0,
                    monitoredOnly = false,
                    useCutoff = scenario.UseCutoff,
                    useCustomFormatScore = scenario.UseCustomFormatScore,
                },
            },
        };
        long baselineAnon = await probe.ReadAnonBytesAsync();
        await probe.ResetPeakAsync();

        await api.UpdateSeekerConfigAsync(seekerRequest);

        Stopwatch clock = Stopwatch.StartNew();
        DateTimeOffset startedAt = DateTimeOffset.UtcNow;

        await api.TriggerJobAsync(scenario.JobType);

        bool sawRunning = false;
        bool timedOut = false;
        TimeSpan maxWait = TimeSpan.FromSeconds(options.MaxWaitSeconds);
        TimeSpan noStartGrace = TimeSpan.FromSeconds(NoStartGraceSeconds);

        async Task<bool> IsJobDoneAsync()
        {
            if (clock.Elapsed > maxWait)
            {
                timedOut = true;
                return true;
            }

            string status = await api.GetJobStatusAsync(scenario.JobType);
            if (status == "Running")
            {
                sawRunning = true;
                return false;
            }

            if (sawRunning)
            {
                return true;
            }

            if (clock.Elapsed > noStartGrace)
            {
                return true;
            }

            return false;
        }

        IReadOnlyList<MemoryTimelinePoint> timeline =
            await probe.SampleUntilAsync(IsJobDoneAsync, options.SampleIntervalMs, clock);

        clock.Stop();

        if (timedOut)
        {
            Console.Error.WriteLine($"warning: job {scenario.JobType} did not report completion within {options.MaxWaitSeconds}s; peak may reflect an incomplete run");
        }
        else if (!sawRunning)
        {
            Console.WriteLine($"note: job {scenario.JobType} finished faster than the {options.SampleIntervalMs}ms poll could observe Running; treated as done after {NoStartGraceSeconds}s grace");
        }

        long peakAnon = timeline.Count > 0 ? timeline.Max(p => p.AnonBytes) : 0;
        long peakCurrent = timeline.Count > 0 ? timeline.Max(p => p.CurrentBytes) : 0;
        long peakFile = timeline.Count > 0 ? timeline.Max(p => p.FileBytes) : 0;

        ContainerStressReport report = new(
            scenario.Name,
            scenario.ArrType,
            options.Items,
            options.EpisodesPerSeries,
            options.Seed,
            peakAnon,
            baselineAnon,
            peakCurrent,
            peakFile,
            clock.ElapsedMilliseconds,
            ContainerReportWriter.TryReadGitSha(),
            startedAt);

        await ContainerReportWriter.WriteAsync(options.OutputDir, report, timeline);
        return 0;
    }
}

internal sealed record DriverOptions(
    string Scenario,
    string AppUrl,
    string MockUrl,
    string AppContainer,
    int Items,
    int EpisodesPerSeries,
    int Seed,
    int SampleIntervalMs,
    int MaxWaitSeconds,
    string OutputDir,
    string AdminUser,
    string AdminPass)
{
    public static DriverOptions? Parse(string[] args)
    {
        Dictionary<string, string> map = new();
        for (int i = 0; i < args.Length - 1; i += 2)
        {
            map[args[i]] = args[i + 1];
        }

        if (!map.TryGetValue("--scenario", out string? scenario) || !map.TryGetValue("--output", out string? output))
        {
            Console.Error.WriteLine("Usage: --mode driver --scenario <name> --output <dir> [--app-url ...] [--mock-url ...] [--app-container ...] [--items N] [--episodes-per-series N] [--seed N] [--sample-interval-ms N] [--max-wait-seconds N]");
            return null;
        }

        return new DriverOptions(
            scenario,
            map.GetValueOrDefault("--app-url", "http://localhost:5000"),
            map.GetValueOrDefault("--mock-url", "http://mock-arr:9100"),
            map.GetValueOrDefault("--app-container", "cleanuparr-stress-app"),
            int.Parse(map.GetValueOrDefault("--items", "1000")),
            int.Parse(map.GetValueOrDefault("--episodes-per-series", "20")),
            int.Parse(map.GetValueOrDefault("--seed", "42")),
            int.Parse(map.GetValueOrDefault("--sample-interval-ms", "500")),
            int.Parse(map.GetValueOrDefault("--max-wait-seconds", "1800")),
            output,
            map.GetValueOrDefault("--admin-user", "stressadmin"),
            map.GetValueOrDefault("--admin-pass", "StressPass123!"));
    }
}
