using System.Collections.Concurrent;
using System.Diagnostics;
using Cleanuparr.Domain.Enums;
using Cleanuparr.StressTests.Generators;

namespace Cleanuparr.StressTests.Driver;

public static class StressDriver
{
    private const int NoStartGraceSeconds = 30;
    private const int SettleSeconds = 30;
    private const int SeekerSearchIntervalMinutes = 360;
    private const string GitRevisionLabel = "org.opencontainers.image.revision";

    public static async Task<int> RunAsync(string[] args)
    {
        DriverOptions? options = DriverOptions.Parse(args);
        if (options is null)
        {
            return 2;
        }

        ScenarioDescriptor scenario = ScenarioDescriptor.Resolve(options.Scenario);

        string? skipReason = GetSkipReason(options.Client, scenario.Kind);
        if (skipReason is not null)
        {
            return await WriteSkippedAsync(options, scenario, skipReason);
        }

        using HttpClient http = new() { BaseAddress = new Uri(options.AppUrl), Timeout = TimeSpan.FromMinutes(30) };
        AppApiClient api = new(http);
        DockerMemoryProbe probe = new(options.AppContainer);
        DatabaseMetricsProbe databaseProbe = new(options);

        await Console.Out.WriteLineAsync($"waiting for app at {options.AppUrl}");
        await api.WaitForHealthAsync(TimeSpan.FromMinutes(3));

        List<string> failures = [];
        List<ScenarioCheck> checks = [];
        Dictionary<string, double> scenarioMetrics = [];
        List<StressRunMetrics> runs = [];
        List<MemoryTimelinePoint> timeline = [];
        DateTimeOffset startedAt = DateTimeOffset.UtcNow;

        if (scenario.Kind is ScenarioKind.Startup)
        {
            await RunStartupScenarioAsync(options, api, databaseProbe, checks, scenarioMetrics, failures);
            return await FinishAsync(options, scenario, runs, startedAt, timeline, scenarioMetrics, checks, failures);
        }

        await api.EnsureAdminAsync(options.AdminUser, options.AdminPass);
        await api.LoginAsync(options.AdminUser, options.AdminPass);

        switch (scenario.Kind)
        {
            case ScenarioKind.ApiPages:
                await RunApiPagesScenarioAsync(options, api, probe, checks, scenarioMetrics, failures);
                break;
            case ScenarioKind.EventCleanup:
                await RunEventCleanupScenarioAsync(options, api, databaseProbe, checks, scenarioMetrics, failures);
                break;
            default:
                await SetupJobScenarioAsync(options, scenario, api);
                DateTimeOffset scenarioStartedAt = DateTimeOffset.UtcNow;
                foreach (int iteration in Enumerable.Range(1, options.Repeat))
                {
                    StressRunMetrics run = await RunOnceAsync(
                        options, scenario, api, probe, databaseProbe, iteration, timeline, failures);
                    runs.Add(run);

                    if (failures.Count > 0)
                    {
                        // The job may still run and would distort the next measurement.
                        break;
                    }
                }

                await ValidateJobScenarioAsync(
                    options, scenario, databaseProbe, scenarioStartedAt, checks, scenarioMetrics, failures);
                break;
        }

        return await FinishAsync(options, scenario, runs, startedAt, timeline, scenarioMetrics, checks, failures);
    }

    private static async Task SetupJobScenarioAsync(
        DriverOptions options,
        ScenarioDescriptor scenario,
        AppApiClient api)
    {
        switch (scenario.Kind)
        {
            case ScenarioKind.Seeker:
            case ScenarioKind.CustomFormatScoreSync:
                await SetupSeekerLikeScenarioAsync(options, scenario, api);
                break;
            case ScenarioKind.QueueCleaner:
                await api.EnsureDownloadClientAsync(ClientName(options.Client), options.MockUrl, options.Client);
                await CreateArrInstanceAsync(api, options, scenario);
                await api.EnsureStallRuleAsync(StressTorrentRules.StallRuleName, StressTorrentRules.QueueMaxStrikes);
                await api.EnsureSlowRuleAsync(StressTorrentRules.SlowRuleName, StressTorrentRules.QueueMaxStrikes, StressTorrentRules.SlowMinSpeed);
                break;
            case ScenarioKind.MalwareBlocker:
                await api.EnsureDownloadClientAsync(ClientName(options.Client), options.MockUrl, options.Client);
                await CreateArrInstanceAsync(api, options, scenario);
                await api.UpdateMalwareBlockerConfigAsync($"{options.MockUrl.TrimEnd('/')}/stress/blocklist");
                break;
            case ScenarioKind.DownloadCleaner:
                Guid clientId = await api.EnsureDownloadClientAsync(ClientName(options.Client), options.MockUrl, options.Client);
                await api.UpdateDownloadCleanerConfigAsync();
                foreach (SeedingRuleDescription rule in StressTorrentRules.SeedingRules)
                {
                    await api.EnsureSeedingRuleAsync(clientId, rule.Name, StressTorrentRules.BuildSeedingRulePayload(rule, options.Client));
                }

                break;
            default:
                throw new InvalidOperationException($"scenario {scenario.Name} has no job setup");
        }
    }

    private static async Task SetupSeekerLikeScenarioAsync(
        DriverOptions options,
        ScenarioDescriptor scenario,
        AppApiClient api)
    {
        Guid instanceId = await CreateArrInstanceAsync(api, options, scenario);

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
    }

    private static async Task<Guid> CreateArrInstanceAsync(
        AppApiClient api,
        DriverOptions options,
        ScenarioDescriptor scenario)
    {
        return await api.CreateArrInstanceAsync(
            scenario.ArrType,
            "stress",
            options.MockUrl,
            $"{scenario.ArrType}-api-key",
            3f);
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
        string jobType = scenario.JobType
            ?? throw new InvalidOperationException($"scenario {scenario.Name} has no job type");

        long baselineAnon = await probe.ReadAnonBytesAsync();
        long cpuStartUsec = await probe.ReadCpuUsageUsecAsync();
        long? dbSizeBefore = await databaseProbe.ReadDatabaseSizeBytesAsync();
        await probe.ResetPeakAsync();

        DateTimeOffset startedAt = DateTimeOffset.UtcNow;
        Stopwatch clock = Stopwatch.StartNew();
        List<MemoryTimelinePoint> jobTimeline = [];
        long totalJobDurationTicks = 0;
        bool hasJobDuration = false;
        bool neverStarted = false;

        for (int pass = 1; pass <= scenario.JobPasses; pass++)
        {
            JobRunSnapshot? baselineRun = await TryReadLatestJobRunAsync(databaseProbe, jobType);
            DateTimeOffset triggeredAt = DateTimeOffset.UtcNow;
            await api.TriggerJobAsync(jobType);

            Stopwatch passClock = Stopwatch.StartNew();
            JobRunSnapshot? latestRun = null;
            JobRunWaitState waitState = JobRunWaitState.Waiting;
            TimeSpan maxWait = TimeSpan.FromSeconds(options.MaxWaitSeconds);
            TimeSpan noStartGrace = TimeSpan.FromSeconds(NoStartGraceSeconds);

            async Task<bool> IsJobDoneAsync()
            {
                try
                {
                    latestRun = await databaseProbe.ReadLatestJobRunAsync(jobType);
                }
                catch (Exception ex)
                {
                    await Console.Error.WriteLineAsync($"warning: could not poll job run row: {ex.Message}");
                }

                waitState = JobRunWaitPolicy.Evaluate(
                    latestRun,
                    baselineRun?.Id,
                    triggeredAt,
                    passClock.Elapsed,
                    maxWait,
                    noStartGrace);
                return waitState is not JobRunWaitState.Waiting;
            }

            IReadOnlyList<MemoryTimelinePoint> passTimeline =
                await probe.SampleUntilAsync(IsJobDoneAsync, options.SampleIntervalMs, clock);
            jobTimeline.AddRange(passTimeline);

            if (waitState is JobRunWaitState.Completed)
            {
                if (latestRun?.CompletedAt is not null)
                {
                    totalJobDurationTicks += (latestRun.CompletedAt.Value - latestRun.StartedAt).Ticks;
                    hasJobDuration = true;
                }

                continue;
            }

            string passLabel = scenario.JobPasses > 1 ? $" pass {pass}" : string.Empty;
            if (waitState is JobRunWaitState.TimedOut)
            {
                failures.Add($"job {jobType}{passLabel} did not complete within {options.MaxWaitSeconds}s");
                await Console.Error.WriteLineAsync($"warning: job {jobType}{passLabel} did not complete within {options.MaxWaitSeconds}s; peak may reflect an incomplete run");
            }
            else if (waitState is JobRunWaitState.NeverStarted)
            {
                neverStarted = true;
                failures.Add($"job {jobType}{passLabel} did not start within {NoStartGraceSeconds}s");
            }
            else if (waitState is JobRunWaitState.Failed)
            {
                string error = latestRun?.ErrorMessage ?? "unknown error";
                failures.Add($"job {jobType}{passLabel} failed: {error}");
                await Console.Error.WriteLineAsync($"warning: job {jobType}{passLabel} ended as Failed: {error}");
            }

            break;
        }

        long jobWallMs = clock.ElapsedMilliseconds;

        long cpuEndUsec = await probe.ReadCpuUsageUsecAsync();
        long cpuMs = Math.Max(0, (cpuEndUsec - cpuStartUsec + 500) / 1000);

        List<MemoryTimelinePoint> runTimeline = new(jobTimeline);
        MemoryTimelinePoint? settledPoint = await probe.SampleForAsync(
            SettleSeconds * 1000,
            options.SampleIntervalMs,
            clock,
            runTimeline);
        long? jobDurationMs = null;
        if (hasJobDuration)
        {
            jobDurationMs = (long)Math.Round(totalJobDurationTicks / (double)TimeSpan.TicksPerMillisecond);
        }
        else if (!neverStarted)
        {
            jobDurationMs = await databaseProbe.ReadJobDurationMsAsync(jobType, startedAt);
        }
        long? dbSizeAfter = await databaseProbe.ReadDatabaseSizeBytesAsync();
        clock.Stop();

        MemoryTimelinePoint? lastPoint = settledPoint ?? (runTimeline.Count > 0 ? runTimeline[^1] : null);
        long settledAnon = lastPoint?.AnonBytes ?? 0;
        long settledCurrent = lastPoint?.CurrentBytes ?? 0;
        long settledFile = lastPoint?.FileBytes ?? 0;

        long peakAnon = runTimeline.Count > 0 ? runTimeline.Max(point => point.AnonBytes) : 0;
        long peakCurrent = runTimeline.Count > 0 ? runTimeline.Max(point => point.CurrentBytes) : 0;
        long peakFile = runTimeline.Count > 0 ? runTimeline.Max(point => point.FileBytes) : 0;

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

    private static async Task<JobRunSnapshot?> TryReadLatestJobRunAsync(
        DatabaseMetricsProbe databaseProbe,
        string jobType)
    {
        try
        {
            return await databaseProbe.ReadLatestJobRunAsync(jobType);
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync($"warning: could not read baseline job run: {ex.Message}");
            return null;
        }
    }

    private static async Task ValidateJobScenarioAsync(
        DriverOptions options,
        ScenarioDescriptor scenario,
        DatabaseMetricsProbe databaseProbe,
        DateTimeOffset scenarioStartedAt,
        List<ScenarioCheck> checks,
        Dictionary<string, double> scenarioMetrics,
        List<string> failures)
    {
        switch (scenario.Kind)
        {
            case ScenarioKind.Seeker:
                long searches = await databaseProbe.CountEventsByTypeAsync("searchtriggered", scenarioStartedAt);
                AddCheck(checks, failures, "seeker-searches-triggered", searches > 0, $"searches={searches}");
                scenarioMetrics["seekerSearches"] = searches;
                break;
            case ScenarioKind.CustomFormatScoreSync:
                long syncedScores = await databaseProbe.CountSyncedScoresAsync(scenarioStartedAt);
                AddCheck(checks, failures, "cfsync-scores-synced", syncedScores > 0, $"syncedScores={syncedScores}");
                scenarioMetrics["cfsyncSyncedScores"] = syncedScores;
                break;
            case ScenarioKind.QueueCleaner:
                await ValidateQueueCleanerAsync(
                    options, scenario, databaseProbe, scenarioStartedAt, checks, scenarioMetrics, failures);
                break;
            case ScenarioKind.MalwareBlocker:
                await ValidateMalwareBlockerAsync(
                    options, scenario, databaseProbe, scenarioStartedAt, checks, scenarioMetrics, failures);
                break;
            case ScenarioKind.DownloadCleaner:
                await ValidateDownloadCleanerAsync(
                    options, scenario, databaseProbe, scenarioStartedAt, checks, scenarioMetrics, failures);
                break;
        }
    }

    private static async Task ValidateQueueCleanerAsync(
        DriverOptions options,
        ScenarioDescriptor scenario,
        DatabaseMetricsProbe databaseProbe,
        DateTimeOffset scenarioStartedAt,
        List<ScenarioCheck> checks,
        Dictionary<string, double> scenarioMetrics,
        List<string> failures)
    {
        TorrentDataGenerator generator = StressTorrentRules.CreateGenerator(options);
        int effective = StressTorrentRules.EffectiveQueueItems(options);
        int totalPasses = options.Repeat * scenario.JobPasses;
        int limitItems = StressTorrentRules.CountQueueLimitItems(generator, effective);
        int stalledItems = generator.GenerateTorrents()
            .Count(torrent => torrent.Index < effective && torrent.Profile is TorrentLoadProfile.StalledDownloading);
        int slowItems = generator.GenerateTorrents()
            .Count(torrent => torrent.Index < effective && torrent.Profile is TorrentLoadProfile.SlowDownloading);
        int expectedStalledStrikes = stalledItems * totalPasses;
        int expectedSlowStrikes = slowItems * totalPasses;
        int deletionsPerItem = totalPasses >= StressTorrentRules.QueueMaxStrikes
            ? totalPasses - StressTorrentRules.QueueMaxStrikes + 1
            : 0;
        int expectedDeleted = limitItems * deletionsPerItem;

        long stalledStrikes = await databaseProbe.CountStrikesAsync("stalled", scenarioStartedAt);
        long slowStrikes = await databaseProbe.CountStrikesAsync("slowspeed", scenarioStartedAt);
        long deleted = await WaitForCountAsync(
            () => databaseProbe.CountEventsByTypeAsync("queueitemdeleted", scenarioStartedAt),
            expectedDeleted,
            TimeSpan.FromSeconds(60));

        AddCheck(checks, failures, "queue-stall-strikes", stalledStrikes == expectedStalledStrikes,
            $"expected={expectedStalledStrikes} actual={stalledStrikes}");
        AddCheck(checks, failures, "queue-slow-strikes", slowStrikes == expectedSlowStrikes,
            $"expected={expectedSlowStrikes} actual={slowStrikes}");
        AddCheck(checks, failures, "queue-limit-share", limitItems > 0 && limitItems < effective,
            $"limit={limitItems} effective={effective}");
        AddCheck(checks, failures, "queue-items-deleted", deleted == expectedDeleted,
            $"expected={expectedDeleted} actual={deleted}");

        scenarioMetrics["queueLimitItems"] = limitItems;
        scenarioMetrics["queueDeletedItems"] = deleted;
    }

    private static async Task ValidateMalwareBlockerAsync(
        DriverOptions options,
        ScenarioDescriptor scenario,
        DatabaseMetricsProbe databaseProbe,
        DateTimeOffset scenarioStartedAt,
        List<ScenarioCheck> checks,
        Dictionary<string, double> scenarioMetrics,
        List<string> failures)
    {
        TorrentDataGenerator generator = StressTorrentRules.CreateGenerator(options);
        int effective = StressTorrentRules.EffectiveQueueItems(options);
        int totalPasses = options.Repeat * scenario.JobPasses;
        int blockedTorrents = StressTorrentRules.CountBlockedTorrents(generator, effective);
        int blockedFiles = StressTorrentRules.CountBlockedFiles(generator, effective);
        int unblockedFiles = StressTorrentRules.CountUnblockedFiles(generator, effective);
        int expected = blockedTorrents * totalPasses;

        long marked = await databaseProbe.CountEventsByTypeAsync("downloadmarkedfordeletion", scenarioStartedAt);
        long deleted = await WaitForCountAsync(
            () => databaseProbe.CountEventsByTypeAsync("queueitemdeleted", scenarioStartedAt),
            expected,
            TimeSpan.FromSeconds(60));

        AddCheck(checks, failures, "malware-blocked-share",
            blockedFiles > 0 && unblockedFiles > 0 && blockedTorrents > 0,
            $"blockedFiles={blockedFiles} unblockedFiles={unblockedFiles} blockedTorrents={blockedTorrents} effective={effective}");
        AddCheck(checks, failures, "malware-marked-for-deletion", marked == expected,
            $"expected={expected} actual={marked}");
        AddCheck(checks, failures, "malware-items-deleted", deleted == expected,
            $"expected={expected} actual={deleted}");

        scenarioMetrics["malwareBlockedFiles"] = blockedFiles;
        scenarioMetrics["malwareBlockedTorrents"] = blockedTorrents;
        scenarioMetrics["malwareDeletedItems"] = deleted;
    }

    private static async Task ValidateDownloadCleanerAsync(
        DriverOptions options,
        ScenarioDescriptor scenario,
        DatabaseMetricsProbe databaseProbe,
        DateTimeOffset scenarioStartedAt,
        List<ScenarioCheck> checks,
        Dictionary<string, double> scenarioMetrics,
        List<string> failures)
    {
        TorrentDataGenerator generator = StressTorrentRules.CreateGenerator(options);
        int expectedPerPass = StressTorrentRules.CountSeedingCleanups(generator, options.Client);
        int totalPasses = options.Repeat * scenario.JobPasses;
        int expected = expectedPerPass * totalPasses;

        long cleaned = await WaitForCountAsync(
            () => databaseProbe.CountEventsByTypeAsync("downloadcleaned", scenarioStartedAt),
            expected,
            TimeSpan.FromSeconds(60));

        AddCheck(checks, failures, "download-cleaner-expected", expectedPerPass > 0,
            $"expectedPerPass={expectedPerPass} torrents={options.TorrentCount}");
        AddCheck(checks, failures, "download-cleaner-cleanups", cleaned == expected,
            $"expected={expected} actual={cleaned}");

        scenarioMetrics["downloadCleanerExpectedPerPass"] = expectedPerPass;
        scenarioMetrics["downloadCleanerCleanups"] = cleaned;
    }

    private static async Task<long> WaitForCountAsync(
        Func<Task<long>> read,
        long expected,
        TimeSpan timeout)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + timeout;
        long value = await read();
        while (value < expected && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(250);
            value = await read();
        }

        return value;
    }

    private static async Task RunApiPagesScenarioAsync(
        DriverOptions options,
        AppApiClient api,
        DockerMemoryProbe probe,
        List<ScenarioCheck> checks,
        Dictionary<string, double> scenarioMetrics,
        List<string> failures)
    {
        ApiPageEndpoint[] endpoints =
        [
            new ApiPageEndpoint("stats", "/api/v2/stats?hours=720"),
            new ApiPageEndpoint("stats-timeline", "/api/v2/stats/timeline?metric=events&hours=720"),
            new ApiPageEndpoint("events", "/api/events?page=1&pageSize=50"),
            new ApiPageEndpoint("events-filtered", "/api/events?page=2&pageSize=25&severity=Warning&eventType=ArrUnreachable&search=1"),
            new ApiPageEndpoint("events-timeline", "/api/events/timeline?hours=720"),
            new ApiPageEndpoint("strikes", "/api/strikes?page=1&pageSize=50"),
            new ApiPageEndpoint("strikes-recent", "/api/strikes/recent?count=20"),
            new ApiPageEndpoint("search-stats", "/api/seeker/search-stats/summary"),
            new ApiPageEndpoint("search-events", "/api/seeker/search-stats/events?page=1&pageSize=50"),
            new ApiPageEndpoint("jobs", "/api/jobs"),
            new ApiPageEndpoint("job-page", "/api/jobs/QueueCleaner"),
        ];

        ConcurrentDictionary<string, ConcurrentBag<double>> latencies = new();
        foreach (ApiPageEndpoint endpoint in endpoints)
        {
            latencies[endpoint.Name] = [];
        }

        ConcurrentBag<string> statusErrors = [];
        List<ApiPageRequest> requests = [];
        foreach (ApiPageEndpoint endpoint in endpoints)
        {
            for (int i = 0; i < options.PageRequests; i++)
            {
                requests.Add(new ApiPageRequest(endpoint.Name, endpoint.Path));
            }
        }

        long cpuStartUsec = await probe.ReadCpuUsageUsecAsync();
        Stopwatch benchmarkClock = Stopwatch.StartNew();
        await Parallel.ForEachAsync(
            requests,
            new ParallelOptions { MaxDegreeOfParallelism = options.PageConcurrency },
            async (request, cancellationToken) =>
            {
                Stopwatch requestClock = Stopwatch.StartNew();
                try
                {
                    int status = await api.GetStatusCodeAsync(request.Path);
                    requestClock.Stop();
                    latencies[request.EndpointName].Add(requestClock.Elapsed.TotalMilliseconds);
                    if (status != 200)
                    {
                        statusErrors.Add($"{request.EndpointName}: status {status}");
                    }
                }
                catch (Exception ex)
                {
                    requestClock.Stop();
                    latencies[request.EndpointName].Add(requestClock.Elapsed.TotalMilliseconds);
                    statusErrors.Add($"{request.EndpointName}: {ex.Message}");
                }
            });
        benchmarkClock.Stop();
        long cpuEndUsec = await probe.ReadCpuUsageUsecAsync();
        long cpuMs = Math.Max(0, (cpuEndUsec - cpuStartUsec + 500) / 1000);

        scenarioMetrics["apiRequests"] = requests.Count;
        scenarioMetrics["apiCpuTimeMs"] = cpuMs;
        scenarioMetrics["apiDurationMs"] = benchmarkClock.Elapsed.TotalMilliseconds;

        foreach (ApiPageEndpoint endpoint in endpoints)
        {
            LatencySummary summary = LatencyStatistics.Calculate(latencies[endpoint.Name].ToList());
            scenarioMetrics[$"api.{endpoint.Name}.min"] = summary.Min;
            scenarioMetrics[$"api.{endpoint.Name}.median"] = summary.Median;
            scenarioMetrics[$"api.{endpoint.Name}.p95"] = summary.P95;
            scenarioMetrics[$"api.{endpoint.Name}.max"] = summary.Max;

            List<string> endpointErrors = statusErrors
                .Where(error => error.StartsWith($"{endpoint.Name}:", StringComparison.Ordinal))
                .ToList();
            AddCheck(checks, failures, $"api-{endpoint.Name}", endpointErrors.Count == 0,
                endpointErrors.Count == 0
                    ? $"requests={options.PageRequests} p95={summary.P95:0.##}ms"
                    : $"failed={endpointErrors.Count} first={endpointErrors[0]}");
        }
    }

    private static async Task RunEventCleanupScenarioAsync(
        DriverOptions options,
        AppApiClient api,
        DatabaseMetricsProbe databaseProbe,
        List<ScenarioCheck> checks,
        Dictionary<string, double> scenarioMetrics,
        List<string> failures)
    {
        await api.UpdateHistoryRetentionDaysAsync(options.EventRetentionDays);
        DateTimeOffset plannedRestartAt = DateTimeOffset.UtcNow;
        DateTimeOffset cutoff = plannedRestartAt.AddDays(-options.EventRetentionDays);
        DateTimeOffset keepCutoff = cutoff.AddHours(1);

        long oldBefore = await databaseProbe.CountEventsOlderThanAsync(cutoff);
        long keptBefore = await databaseProbe.CountRealEventsSinceAsync(keepCutoff);
        if (oldBefore == 0)
        {
            AddCheck(checks, failures, "cleanup-seeded-old-rows", false,
                $"no events older than {options.EventRetentionDays} days; reseed the database before running event-cleanup");
            return;
        }

        DateTimeOffset startedAt = await DockerCli.RestartAndReadStartedAtAsync(options.AppContainer);
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(options.MaxWaitSeconds);
        long oldAfter = oldBefore;
        while (oldAfter > 0 && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(250);
            oldAfter = await databaseProbe.CountEventsOlderThanAsync(cutoff);
        }

        DateTimeOffset doneAt = DateTimeOffset.UtcNow;
        long keptAfter = await databaseProbe.CountRealEventsSinceAsync(keepCutoff);
        double cleanupMs = Math.Max(0, (doneAt - startedAt).TotalMilliseconds);

        scenarioMetrics["cleanupMs"] = cleanupMs;
        scenarioMetrics["eventsPruned"] = oldBefore - oldAfter;
        AddCheck(checks, failures, "cleanup-seeded-old-rows", oldBefore > 0,
            $"oldBefore={oldBefore} retentionDays={options.EventRetentionDays}");
        AddCheck(checks, failures, "cleanup-old-events-pruned", oldAfter == 0,
            $"oldBefore={oldBefore} oldAfter={oldAfter}");
        AddCheck(checks, failures, "cleanup-recent-events-kept", keptBefore > 0 && keptAfter == keptBefore,
            $"keptBefore={keptBefore} keptAfter={keptAfter}");
        AddCheck(checks, failures, "cleanup-finished", oldAfter == 0,
            $"cleanupMs={cleanupMs:0.##} startedAt={startedAt:O} doneAt={doneAt:O}");
    }

    private static async Task RunStartupScenarioAsync(
        DriverOptions options,
        AppApiClient api,
        DatabaseMetricsProbe databaseProbe,
        List<ScenarioCheck> checks,
        Dictionary<string, double> scenarioMetrics,
        List<string> failures)
    {
        DateTimeOffset startedAt = await DockerCli.RestartAndReadStartedAtAsync(options.AppContainer);
        DateTimeOffset healthyAt = await api.WaitForHealthAsync(TimeSpan.FromMinutes(3), 25);
        double startupMs = Math.Max(0, (healthyAt - startedAt).TotalMilliseconds);
        long events = await databaseProbe.CountEventsTotalAsync();

        scenarioMetrics["startupMs"] = startupMs;
        AddCheck(checks, failures, "startup-healthy", healthyAt >= startedAt,
            $"startupMs={startupMs:0.##} startedAt={startedAt:O} healthyAt={healthyAt:O}");
        AddCheck(checks, failures, "startup-seeded-database", events > 0, $"events={events}");
    }

    private static string? GetSkipReason(DownloadClientTypeName client, ScenarioKind kind)
    {
        string clientName = client.ToString();
        return kind switch
        {
            ScenarioKind.QueueCleaner when !client.SupportsCapability(DownloadClientCapability.QueueCheck) =>
                $"{clientName} has no queue check",
            ScenarioKind.QueueCleaner when client is DownloadClientTypeName.Sabnzbd =>
                "SABnzbd has no per-item stall or slow rules",
            ScenarioKind.MalwareBlocker when !client.SupportsCapability(DownloadClientCapability.FileBlocking) =>
                $"{clientName} has no file blocking",
            ScenarioKind.MalwareBlocker when client is DownloadClientTypeName.Sabnzbd =>
                "SABnzbd scans completed files on disk, the mock serves no files",
            ScenarioKind.MalwareBlocker when client is DownloadClientTypeName.Amule =>
                "aMule has one file name per download, not a file list",
            ScenarioKind.DownloadCleaner when !client.SupportsCapability(DownloadClientCapability.SeedingCleanup) =>
                $"{clientName} has no seeding rules",
            _ => null,
        };
    }

    private static string ClientName(DownloadClientTypeName client)
    {
        return client == DownloadClientTypeName.qBittorrent
            ? "stress-qbit"
            : $"stress-{client.ToString().ToLowerInvariant()}";
    }

    private static async Task<int> WriteSkippedAsync(DriverOptions options, ScenarioDescriptor scenario, string reason)
    {
        ContainerStressReport report = new(
            scenario.Name,
            scenario.ArrType,
            options.Items,
            options.EpisodesPerSeries,
            options.QueueItems,
            options.Seed,
            1,
            0,
            0,
            0,
            0,
            0,
            0,
            null,
            0,
            null,
            null,
            null,
            DateTimeOffset.UtcNow,
            [],
            new Dictionary<string, MetricStatistics>(),
            new Dictionary<string, double>(),
            [],
            [],
            reason);
        await ContainerReportWriter.WriteAsync(options.OutputDir, report, []);
        return 0;
    }

    private static void AddCheck(
        List<ScenarioCheck> checks,
        List<string> failures,
        string name,
        bool passed,
        string detail)
    {
        checks.Add(new ScenarioCheck(name, passed, detail));
        if (!passed)
        {
            failures.Add($"{name}: {detail}");
        }
    }

    private static async Task<int> FinishAsync(
        DriverOptions options,
        ScenarioDescriptor scenario,
        List<StressRunMetrics> runs,
        DateTimeOffset startedAt,
        List<MemoryTimelinePoint> timeline,
        Dictionary<string, double> scenarioMetrics,
        List<ScenarioCheck> checks,
        List<string> failures)
    {
        string? gitSha = await DockerCli.TryReadLabelAsync(options.AppContainer, GitRevisionLabel);
        ContainerStressReport report = BuildReport(options, scenario, runs, startedAt, scenarioMetrics, checks, failures, gitSha);
        await ContainerReportWriter.WriteAsync(options.OutputDir, report, timeline);
        foreach (string failure in failures)
        {
            await Console.Error.WriteLineAsync($"failure: {failure}");
        }

        return failures.Count == 0 ? 0 : 1;
    }

    private static ContainerStressReport BuildReport(
        DriverOptions options,
        ScenarioDescriptor scenario,
        List<StressRunMetrics> runs,
        DateTimeOffset startedAt,
        Dictionary<string, double> scenarioMetrics,
        List<ScenarioCheck> checks,
        List<string> failures,
        string? gitSha)
    {
        StressRunMetrics? first = runs.Count > 0 ? runs[0] : null;
        return new ContainerStressReport(
            scenario.Name,
            scenario.ArrType,
            options.Items,
            options.EpisodesPerSeries,
            options.QueueItems,
            options.Seed,
            runs.Count > 0 ? runs.Count : 1,
            first?.PeakAnonBytes ?? 0,
            first?.BaselineAnonBytes ?? 0,
            first?.PeakCurrentBytes ?? 0,
            first?.PeakFileBytes ?? 0,
            first?.SettledAnonBytes ?? 0,
            first?.DurationMs ?? 0,
            first?.JobDurationMs,
            first?.CpuTimeMs ?? 0,
            first?.DatabaseSizeBeforeBytes,
            first?.DatabaseSizeAfterBytes,
            gitSha,
            startedAt,
            runs,
            MetricAggregator.Aggregate(runs),
            scenarioMetrics,
            checks,
            failures,
            null);
    }
}
