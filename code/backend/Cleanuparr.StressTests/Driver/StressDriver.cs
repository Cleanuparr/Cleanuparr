using System.Diagnostics;

namespace Cleanuparr.StressTests.Driver;

public static class StressDriver
{
    private const int NoStartGraceSeconds = 30;
    private const int SettleSeconds = 30;
    private const int SeekerSearchIntervalMinutes = 360;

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
        DatabaseMetricsProbe databaseProbe = new(options);

        Console.WriteLine($"waiting for app at {options.AppUrl}");
        await api.WaitForHealthAsync(TimeSpan.FromMinutes(3));

        await api.EnsureAdminAsync(options.AdminUser, options.AdminPass);
        await api.LoginAsync(options.AdminUser, options.AdminPass);

        Guid instanceId = await api.CreateArrInstanceAsync(
            scenario.ArrType, "stress", options.MockUrl, $"{scenario.ArrType}-api-key", 3f);

        object seekerRequest = new
        {
            searchEnabled = scenario.SearchEnabled,
            searchInterval = SeekerSearchIntervalMinutes,
            proactiveSearchEnabled = scenario.ProactiveSearchEnabled,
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
                    includeTags = Array.Empty<string>(),
                    activeDownloadLimit = 100000,
                    minCycleTimeDays = 0,
                    monitoredOnly = false,
                    useCutoff = scenario.UseCutoff,
                    useCustomFormatScore = scenario.UseCustomFormatScore,
                },
            },
        };

        await api.UpdateSeekerConfigAsync(seekerRequest);

        List<StressRunMetrics> runs = new();
        List<MemoryTimelinePoint> timeline = new();
        List<string> failures = new();
        foreach (int iteration in Enumerable.Range(1, options.Repeat))
        {
            StressRunMetrics run = await RunOnceAsync(
                options, scenario, api, probe, databaseProbe, iteration, timeline, failures);
            runs.Add(run);
        }

        DateTimeOffset startedAt = runs.Count > 0 ? runs[0].StartedAtUtc : DateTimeOffset.UtcNow;
        ContainerStressReport report = BuildReport(options, scenario, runs, startedAt);
        await ContainerReportWriter.WriteAsync(options.OutputDir, report, timeline);
        foreach (string failure in failures)
        {
            Console.Error.WriteLine($"failure: {failure}");
        }

        return failures.Count == 0 ? 0 : 1;
    }

    private static async Task<StressRunMetrics> RunOnceAsync(
        DriverOptions options,
        ScenarioDescriptor scenario,
        AppApiClient api,
        DockerMemoryProbe probe,
        DatabaseMetricsProbe databaseProbe,
        int iteration,
        List<MemoryTimelinePoint> timeline,
        List<string> failures)
    {
        JobRunSnapshot? baselineRun = null;
        try
        {
            baselineRun = await databaseProbe.ReadLatestJobRunAsync(scenario.JobType);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"warning: could not read baseline job run: {ex.Message}");
        }

        long baselineAnon = await probe.ReadAnonBytesAsync();
        long cpuStartUsec = await probe.ReadCpuUsageUsecAsync();
        long? dbSizeBefore = await databaseProbe.ReadDatabaseSizeBytesAsync();
        await probe.ResetPeakAsync();

        DateTimeOffset startedAt = DateTimeOffset.UtcNow;
        await api.TriggerJobAsync(scenario.JobType);

        Stopwatch clock = Stopwatch.StartNew();
        JobRunSnapshot? latestRun = null;
        JobRunWaitState waitState = JobRunWaitState.Waiting;
        TimeSpan maxWait = TimeSpan.FromSeconds(options.MaxWaitSeconds);
        TimeSpan noStartGrace = TimeSpan.FromSeconds(NoStartGraceSeconds);

        async Task<bool> IsJobDoneAsync()
        {
            try
            {
                latestRun = await databaseProbe.ReadLatestJobRunAsync(scenario.JobType);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"warning: could not poll job run row: {ex.Message}");
            }

            waitState = JobRunWaitPolicy.Evaluate(
                latestRun,
                baselineRun?.Id,
                startedAt,
                clock.Elapsed,
                maxWait,
                noStartGrace);
            return waitState is not JobRunWaitState.Waiting;
        }

        IReadOnlyList<MemoryTimelinePoint> jobTimeline =
            await probe.SampleUntilAsync(IsJobDoneAsync, options.SampleIntervalMs, clock);
        List<MemoryTimelinePoint> runTimeline = new(jobTimeline);
        long jobWallMs = clock.ElapsedMilliseconds;

        long cpuEndUsec = await probe.ReadCpuUsageUsecAsync();
        long cpuMs = Math.Max(0, (cpuEndUsec - cpuStartUsec + 500) / 1000);

        if (waitState is JobRunWaitState.TimedOut)
        {
            failures.Add($"job {scenario.JobType} did not complete within {options.MaxWaitSeconds}s");
            Console.Error.WriteLine($"warning: job {scenario.JobType} did not complete within {options.MaxWaitSeconds}s; peak may reflect an incomplete run");
        }
        else if (waitState is JobRunWaitState.NeverStarted)
        {
            failures.Add($"job {scenario.JobType} did not start within {NoStartGraceSeconds}s");
        }
        else if (waitState is JobRunWaitState.Failed)
        {
            string error = latestRun?.ErrorMessage ?? "unknown error";
            failures.Add($"job {scenario.JobType} failed: {error}");
            Console.Error.WriteLine($"warning: job {scenario.JobType} ended as Failed: {error}");
        }

        MemoryTimelinePoint? settledPoint = await probe.SampleForAsync(
            SettleSeconds * 1000,
            options.SampleIntervalMs,
            clock,
            runTimeline);
        long? jobDurationMs = await databaseProbe.ReadJobDurationMsAsync(scenario.JobType, startedAt);
        long? dbSizeAfter = await databaseProbe.ReadDatabaseSizeBytesAsync();
        clock.Stop();

        MemoryTimelinePoint? lastPoint = settledPoint ?? (runTimeline.Count > 0 ? runTimeline[^1] : null);
        long settledAnon = lastPoint?.AnonBytes ?? 0;
        long settledCurrent = lastPoint?.CurrentBytes ?? 0;
        long settledFile = lastPoint?.FileBytes ?? 0;

        long peakAnon = runTimeline.Count > 0 ? runTimeline.Max(p => p.AnonBytes) : 0;
        long peakCurrent = runTimeline.Count > 0 ? runTimeline.Max(p => p.CurrentBytes) : 0;
        long peakFile = runTimeline.Count > 0 ? runTimeline.Max(p => p.FileBytes) : 0;

        foreach (MemoryTimelinePoint point in runTimeline)
        {
            timeline.Add(point with { Run = iteration });
        }

        return new StressRunMetrics(
            iteration,
            peakAnon,
            baselineAnon,
            peakCurrent,
            peakFile,
            settledAnon,
            settledCurrent,
            settledFile,
            jobWallMs,
            jobDurationMs,
            cpuMs,
            dbSizeBefore,
            dbSizeAfter,
            startedAt);
    }

    private static ContainerStressReport BuildReport(
        DriverOptions options,
        ScenarioDescriptor scenario,
        List<StressRunMetrics> runs,
        DateTimeOffset startedAt)
    {
        StressRunMetrics first = runs[0];
        return new ContainerStressReport(
            scenario.Name,
            scenario.ArrType,
            options.Items,
            options.EpisodesPerSeries,
            options.QueueItems,
            options.Seed,
            runs.Count,
            first.PeakAnonBytes,
            first.BaselineAnonBytes,
            first.PeakCurrentBytes,
            first.PeakFileBytes,
            first.SettledAnonBytes,
            first.DurationMs,
            first.JobDurationMs,
            first.CpuTimeMs,
            first.DatabaseSizeBeforeBytes,
            first.DatabaseSizeAfterBytes,
            ContainerReportWriter.TryReadGitSha(),
            startedAt,
            runs,
            MetricAggregator.Aggregate(runs));
    }
}
