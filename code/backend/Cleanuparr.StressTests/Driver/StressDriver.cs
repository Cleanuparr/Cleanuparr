using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Cleanuparr.Domain.Enums;
using Cleanuparr.StressTests.Common;
using Cleanuparr.StressTests.Files;
using Cleanuparr.StressTests.Generators;
using Cleanuparr.StressTests.Mock;

namespace Cleanuparr.StressTests.Driver;

public static class StressDriver
{
    private const int NoStartGraceSeconds = 30;
    private const int SettleSeconds = 30;
    private const int SeekerSearchIntervalMinutes = 360;
    private const int OrphanGraceSeconds = 65;
    private const string UnlinkedTargetCategory = "cleanuparr-unlinked";

    public static async Task<int> RunAsync(string[] args)
    {
        DriverOptions? options = DriverOptions.Parse(args);
        if (options is null)
        {
            return 2;
        }

        DateTimeOffset driverStartedAt = DateTimeOffset.UtcNow;
        ScenarioDescriptor scenario = ScenarioDescriptor.Resolve(options.Scenario);
        if (scenario.Kind is ScenarioKind.AllFeatures)
        {
            scenario = scenario with { Name = AllFeaturesSelection.FormatScenarioName(options.Features) };
        }

        IStressTarget target = StressTargetFactory.Create(options);

        string? skipReason = GetSkipReason(options.Client, scenario.Kind, options.Features);
        if (skipReason is not null)
        {
            return await WriteSkippedAsync(options, scenario, skipReason, target);
        }

        using HttpClient http = new() { BaseAddress = new Uri(options.AppUrl), Timeout = TimeSpan.FromMinutes(30) };
        AppApiClient api = new(http);
        using HttpClient mockHttp = new() { BaseAddress = new Uri(options.MockAdminUrl), Timeout = TimeSpan.FromMinutes(2) };
        MockAdminClient mockAdmin = new(mockHttp);
        DatabaseMetricsProbe databaseProbe = new(options, target);

        await target.StartAsync();
        try
        {
            DateTimeOffset appStartedAt = await target.ReadStartedAtAsync();
            await Console.Out.WriteLineAsync($"waiting for app at {options.AppUrl}");
            HealthWaitResult health = await api.WaitForHealthResultAsync(TimeSpan.FromMinutes(3));
            double? initialStartupMs = ComputeInitialStartupMs(driverStartedAt, appStartedAt, health);

            List<string> failures = [];
            List<ScenarioCheck> checks = [];
            Dictionary<string, double> scenarioMetrics = [];
            List<StressRunMetrics> runs = [];
            List<MemoryTimelinePoint> timeline = [];
            Dictionary<string, double> jobDurations = [];
            Dictionary<string, long> eventsBefore = [];
            Dictionary<string, long> eventsAfter = [];
            DateTimeOffset startedAt = DateTimeOffset.UtcNow;

            await api.EnsureAdminAsync(options.AdminUser, options.AdminPass);
            await api.LoginAsync(options.AdminUser, options.AdminPass);
            string appliedLogLevel = await api.UpdateLogLevelAsync(options.LogLevel);

            if (scenario.Kind is ScenarioKind.Startup)
            {
                await RunStartupScenarioAsync(options, target, api, databaseProbe, checks, scenarioMetrics, failures);
                return await FinishAsync(
                    options, target, appliedLogLevel, scenario, runs, startedAt, timeline, scenarioMetrics, checks, failures, jobDurations, eventsBefore, eventsAfter, initialStartupMs);
            }

            switch (scenario.Kind)
            {
                case ScenarioKind.ApiPages:
                    await RunApiPagesScenarioAsync(options, api, target, checks, scenarioMetrics, failures);
                    break;
                case ScenarioKind.EventCleanup:
                    await RunEventCleanupScenarioAsync(options, target, api, databaseProbe, checks, scenarioMetrics, failures);
                    break;
                case ScenarioKind.Idle:
                    await RunIdleScenarioAsync(options, api, target, databaseProbe, runs, timeline, checks, scenarioMetrics, failures);
                    break;
                case ScenarioKind.LongRun:
                    await RunLongRunScenarioAsync(
                        options, api, target, databaseProbe, runs, timeline, checks, scenarioMetrics, failures, eventsBefore, eventsAfter);
                    break;
                case ScenarioKind.AllFeatures:
                    await RunAllFeaturesScenarioAsync(
                        options, api, target, databaseProbe, mockAdmin, runs, timeline, checks, scenarioMetrics, failures, jobDurations);
                    break;
                case ScenarioKind.OrphanedFiles:
                    await RunOrphanedFilesScenarioAsync(
                        options, api, target, databaseProbe, runs, timeline, checks, scenarioMetrics, failures);
                    break;
                case ScenarioKind.Hardlinks:
                    await RunHardlinksScenarioAsync(
                        options, api, target, databaseProbe, mockAdmin, runs, timeline, checks, scenarioMetrics, failures);
                    break;
                default:
                    await SetupJobScenarioAsync(options, scenario, api);
                    DateTimeOffset scenarioStartedAt = DateTimeOffset.UtcNow;
                    foreach (int iteration in Enumerable.Range(1, options.Repeat))
                    {
                        StressRunMetrics run = await RunOnceAsync(
                            options, scenario, api, target, databaseProbe, iteration, timeline, failures);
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

            return await FinishAsync(
                options,
                target,
                appliedLogLevel,
                scenario,
                runs,
                startedAt,
                timeline,
                scenarioMetrics,
                checks,
                failures,
                jobDurations,
                eventsBefore,
                eventsAfter,
                initialStartupMs);
        }
        finally
        {
            await target.StopAsync();
        }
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
                await CreateDownloadClientsAsync(api, options);
                await CreateArrInstancesAsync(api, options, scenario);
                await api.EnsureStallRuleAsync(StressTorrentRules.StallRuleName, StressTorrentRules.QueueMaxStrikes);
                await api.EnsureSlowRuleAsync(StressTorrentRules.SlowRuleName, StressTorrentRules.QueueMaxStrikes, StressTorrentRules.SlowMinSpeed);
                break;
            case ScenarioKind.MalwareBlocker:
            case ScenarioKind.MalwareBlockerPatterns:
                await CreateDownloadClientsAsync(api, options);
                await CreateArrInstancesAsync(api, options, scenario);
                string blocklistUrl = scenario.Kind is ScenarioKind.MalwareBlockerPatterns
                    ? $"{options.MockUrl.TrimEnd('/')}/stress/blocklist-patterns?patterns={options.BlocklistPatterns}"
                    : $"{options.MockUrl.TrimEnd('/')}/stress/blocklist";
                await api.UpdateMalwareBlockerConfigAsync(blocklistUrl);
                break;
            case ScenarioKind.DownloadCleaner:
                List<Guid> clientIds = await CreateDownloadClientsAsync(api, options);
                await api.UpdateDownloadCleanerConfigAsync();
                foreach (Guid clientId in clientIds)
                {
                    foreach (SeedingRuleDescription rule in StressTorrentRules.SeedingRules)
                    {
                        await api.EnsureSeedingRuleAsync(clientId, rule.Name, StressTorrentRules.BuildSeedingRulePayload(rule, options.Client));
                    }
                }

                break;
            default:
                throw new InvalidOperationException($"scenario {scenario.Name} has no job setup");
        }
    }

    public static async Task SetupSeekerLikeScenarioAsync(
        DriverOptions options,
        ScenarioDescriptor scenario,
        AppApiClient api)
    {
        Guid[] instanceIds = (await CreateArrInstancesAsync(api, options, scenario)).ToArray();
        object seekerRequest = BuildSeekerRequest(
            instanceIds,
            scenario.SearchEnabled,
            scenario.ProactiveSearchEnabled,
            scenario.UseCustomFormatScore,
            scenario.UseCutoff);
        await api.UpdateSeekerConfigAsync(seekerRequest);
    }

    private static object BuildSeekerRequest(
        IReadOnlyList<Guid> instanceIds,
        bool searchEnabled,
        bool proactiveSearchEnabled,
        bool useCustomFormatScore,
        bool useCutoff,
        int searchInterval = SeekerSearchIntervalMinutes,
        int activeDownloadLimit = 100000,
        int minCycleTimeDays = 0,
        bool monitoredOnly = false,
        int postReleaseGraceHours = 0)
    {
        return new
        {
            searchEnabled,
            searchInterval,
            proactiveSearchEnabled,
            selectionStrategy = "BalancedWeighted",
            useRoundRobin = true,
            postReleaseGraceHours,
            instances = instanceIds.Select(instanceId => new
            {
                arrInstanceId = instanceId,
                enabled = true,
                skipTags = Array.Empty<string>(),
                includeTags = Array.Empty<string>(),
                activeDownloadLimit,
                minCycleTimeDays,
                monitoredOnly,
                useCutoff,
                useCustomFormatScore,
            }).ToArray(),
        };
    }

    private static async Task<List<Guid>> CreateArrInstancesAsync(
        AppApiClient api,
        DriverOptions options,
        ScenarioDescriptor scenario)
    {
        List<Guid> ids = [];
        for (int index = 0; index < options.ArrInstances; index++)
        {
            string name = index == 0 ? "stress" : $"stress-{index}";
            Guid id = await api.CreateArrInstanceAsync(
                scenario.ArrType,
                name,
                MockTopology.ArrUrl(options.MockUrl, index),
                $"{scenario.ArrType}-api-key",
                3f);
            ids.Add(id);
        }

        return ids;
    }

    private static async Task<List<Guid>> CreateDownloadClientsAsync(
        AppApiClient api,
        DriverOptions options,
        string? downloadDirectorySource = null,
        Func<int, string?>? downloadDirectoryTarget = null)
    {
        List<Guid> ids = [];
        for (int index = 0; index < options.ClientInstances; index++)
        {
            string name = index == 0 ? ClientName(options.Client) : $"{ClientName(options.Client)}-{index}";
            string url = MockTopology.ClientUrl(options.MockUrl, index);
            Guid id = await api.EnsureDownloadClientAsync(
                name,
                url,
                options.Client,
                downloadDirectorySource,
                downloadDirectoryTarget?.Invoke(index));
            ids.Add(id);
        }

        return ids;
    }

    private static string DownloadsDirectoryForClient(DriverOptions options, IStressTarget target, int clientIndex)
    {
        return options.ClientInstances == 1
            ? Path.Combine(target.DataRoot, "downloads")
            : Path.Combine(target.DataRoot, $"downloads-{clientIndex}");
    }

    private static string OrphanedDirectoryForClient(DriverOptions options, IStressTarget target, int clientIndex)
    {
        return options.ClientInstances == 1
            ? Path.Combine(target.DataRoot, "orphaned")
            : Path.Combine(target.DataRoot, $"orphaned-{clientIndex}");
    }

    private static async Task<StressRunMetrics> RunOnceAsync(
        DriverOptions options,
        ScenarioDescriptor scenario,
        AppApiClient api,
        IStressTarget target,
        DatabaseMetricsProbe databaseProbe,
        int iteration,
        List<MemoryTimelinePoint> timeline,
        List<string> failures)
    {
        string jobType = scenario.JobType
            ?? throw new InvalidOperationException($"scenario {scenario.Name} has no job type");

        long baselineAnon = await target.ReadAnonBytesAsync();
        long cpuStartUsec = await target.ReadCpuUsageUsecAsync();
        long? dbSizeBefore = await databaseProbe.ReadDatabaseSizeBytesAsync();
        await target.ResetPeakAsync();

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
                await target.SampleUntilAsync(IsJobDoneAsync, options.SampleIntervalMs, clock);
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

        long cpuEndUsec = await target.ReadCpuUsageUsecAsync();
        long cpuMs = Math.Max(0, (cpuEndUsec - cpuStartUsec + 500) / 1000);

        List<MemoryTimelinePoint> runTimeline = new(jobTimeline);
        MemoryTimelinePoint? settledPoint = await target.SampleForAsync(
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
        long? peakOverride = await target.ReadPeakMemoryBytesAsync();
        clock.Stop();

        MemoryTimelinePoint? lastPoint = settledPoint ?? (runTimeline.Count > 0 ? runTimeline[^1] : null);
        long settledAnon = lastPoint?.AnonBytes ?? 0;
        long settledCurrent = lastPoint?.CurrentBytes ?? 0;
        long settledFile = lastPoint?.FileBytes ?? 0;

        long peakAnon = runTimeline.Count > 0 ? runTimeline.Max(point => point.AnonBytes) : 0;
        long peakCurrent = runTimeline.Count > 0 ? runTimeline.Max(point => point.CurrentBytes) : 0;
        long peakFile = runTimeline.Count > 0 ? runTimeline.Max(point => point.FileBytes) : 0;
        if (peakOverride is not null)
        {
            peakAnon = Math.Max(peakAnon, peakOverride.Value);
            peakCurrent = Math.Max(peakCurrent, peakOverride.Value);
        }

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
            case ScenarioKind.MalwareBlockerPatterns:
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

    private static async Task SetupOrphanedFilesAsync(
        DriverOptions options,
        IStressTarget target,
        AppApiClient api)
    {
        List<Guid> clientIds = await CreateDownloadClientsAsync(
            api,
            options,
            "/downloads",
            index => DownloadsDirectoryForClient(options, target, index));
        await api.UpdateDownloadCleanerConfigAsync();
        for (int index = 0; index < clientIds.Count; index++)
        {
            await api.UpdateOrphanedFilesConfigAsync(
                clientIds[index],
                [DownloadsDirectoryForClient(options, target, index)],
                OrphanedDirectoryForClient(options, target, index),
                minFileAgeHours: 0);
            await api.UpdateUnlinkedConfigAsync(
                clientIds[index],
                StressTorrentRules.Categories,
                UnlinkedTargetCategory,
                enabled: false);
        }
    }

    private static async Task SetupHardlinksAsync(
        DriverOptions options,
        IStressTarget target,
        AppApiClient api)
    {
        List<Guid> clientIds = await CreateDownloadClientsAsync(
            api,
            options,
            "/downloads",
            _ => Path.Combine(target.DataRoot, "downloads"));
        await api.UpdateDownloadCleanerConfigAsync();
        foreach (Guid clientId in clientIds)
        {
            await api.UpdateUnlinkedConfigAsync(
                clientId,
                StressTorrentRules.Categories,
                UnlinkedTargetCategory,
                enabled: true);
        }
    }

    private static async Task SetupIdleAsync(
        DriverOptions options,
        ScenarioDescriptor scenario,
        AppApiClient api)
    {
        await CreateDownloadClientsAsync(api, options);
        await CreateArrInstancesAsync(api, options, scenario);
        await api.SetAllJobsDisabledAsync();
    }

    private static async Task SetupLongRunAsync(
        DriverOptions options,
        ScenarioDescriptor scenario,
        AppApiClient api)
    {
        List<Guid> clientIds = await CreateDownloadClientsAsync(api, options);
        Guid[] instanceIds = (await CreateArrInstancesAsync(api, options, scenario)).ToArray();
        await api.UpdateQueueCleanerConfigAsync(true, "0 0/5 * * * ?");
        await api.EnsureStallRuleAsync(StressTorrentRules.StallRuleName, StressTorrentRules.QueueMaxStrikes);
        await api.EnsureSlowRuleAsync(StressTorrentRules.SlowRuleName, StressTorrentRules.QueueMaxStrikes, StressTorrentRules.SlowMinSpeed);
        await api.UpdateMalwareBlockerConfigAsync(
            $"{options.MockUrl.TrimEnd('/')}/stress/blocklist",
            enabled: true,
            cronExpression: "0/5 * * * * ?");
        await api.UpdateDownloadCleanerConfigAsync(true, "0 0/5 * * * ?");
        foreach (Guid clientId in clientIds)
        {
            foreach (SeedingRuleDescription rule in StressTorrentRules.SeedingRules)
            {
                await api.EnsureSeedingRuleAsync(clientId, rule.Name, StressTorrentRules.BuildSeedingRulePayload(rule, options.Client));
            }
        }

        await api.UpdateSeekerConfigAsync(
            BuildSeekerRequest(
                instanceIds,
                searchEnabled: true,
                proactiveSearchEnabled: true,
                useCustomFormatScore: true,
                useCutoff: false,
                searchInterval: 10,
                activeDownloadLimit: 3,
                minCycleTimeDays: 7,
                monitoredOnly: true,
                postReleaseGraceHours: 6));
    }

    private static async Task<Guid[]> SetupAllFeaturesAsync(
        DriverOptions options,
        IStressTarget target,
        ScenarioDescriptor scenario,
        AppApiClient api)
    {
        List<Guid> clientIds = await CreateDownloadClientsAsync(
            api,
            options,
            "/downloads",
            index => DownloadsDirectoryForClient(options, target, index));
        Guid[] instanceIds = (await CreateArrInstancesAsync(api, options, scenario)).ToArray();

        if (options.Features.Contains(AllFeaturesFeature.QueueCleaner))
        {
            await api.UpdateQueueCleanerConfigAsync(true, "0 0 */6 * * ?");
            await api.EnsureStallRuleAsync(StressTorrentRules.StallRuleName, StressTorrentRules.QueueMaxStrikes);
            await api.EnsureSlowRuleAsync(StressTorrentRules.SlowRuleName, StressTorrentRules.QueueMaxStrikes, StressTorrentRules.SlowMinSpeed);
        }

        if (options.Features.Contains(AllFeaturesFeature.MalwareBlocker))
        {
            await api.UpdateMalwareBlockerConfigAsync($"{options.MockUrl.TrimEnd('/')}/stress/blocklist");
        }

        if (options.Features.Contains(AllFeaturesFeature.DownloadCleaner))
        {
            await api.UpdateDownloadCleanerConfigAsync();
            for (int index = 0; index < clientIds.Count; index++)
            {
                await api.UpdateOrphanedFilesConfigAsync(
                    clientIds[index],
                    [DownloadsDirectoryForClient(options, target, index)],
                    OrphanedDirectoryForClient(options, target, index),
                    minFileAgeHours: 0);
                await api.UpdateUnlinkedConfigAsync(
                    clientIds[index],
                    StressTorrentRules.Categories,
                    UnlinkedTargetCategory,
                    enabled: false);
            }

            for (int index = 0; index < options.ClientInstances; index++)
            {
                FilesOptions files = FilesHelperRunner.BuildOptions(options, target.DataRoot, FilesLayout.Orphaned, index, options.ClientInstances);
                await target.RunFilesHelperAsync(files);
            }

            await Task.Delay(TimeSpan.FromSeconds(OrphanGraceSeconds));
        }

        if (options.Features.Contains(AllFeaturesFeature.Seeker))
        {
            await api.UpdateSeekerConfigAsync(
                BuildSeekerRequest(instanceIds, searchEnabled: true, proactiveSearchEnabled: true, useCustomFormatScore: false, useCutoff: false));
        }

        return instanceIds;
    }

    private static long ExpectedOrphanCount(DriverOptions options, IStressTarget target)
    {
        long total = 0;
        for (int index = 0; index < options.ClientInstances; index++)
        {
            FilesOptions filesOptions = FilesHelperRunner.BuildOptions(options, target.DataRoot, FilesLayout.Orphaned, index, options.ClientInstances);
            total += FilesRunner.CreateOrphanPlan(filesOptions).OrphanCount;
        }

        return total;
    }

    private static async Task<Dictionary<long, long>> CountOrphanDirectoriesAsync(
        DriverOptions options,
        IStressTarget target,
        string kind)
    {
        List<string> paths = [];
        for (int index = 0; index < options.ClientInstances; index++)
        {
            paths.Add(kind == "downloads"
                ? DownloadsDirectoryForClient(options, target, index)
                : OrphanedDirectoryForClient(options, target, index));
        }

        IReadOnlyDictionary<string, long> counts = await target.CountFilesAsync(paths);
        Dictionary<long, long> result = new();
        long total = 0;
        for (int index = 0; index < paths.Count; index++)
        {
            long value = counts.GetValueOrDefault(paths[index]);
            result[index] = value;
            total += value;
        }

        result[-1] = total;
        return result;
    }

    private static async Task RunOrphanedFilesScenarioAsync(
        DriverOptions options,
        AppApiClient api,
        IStressTarget target,
        DatabaseMetricsProbe databaseProbe,
        List<StressRunMetrics> runs,
        List<MemoryTimelinePoint> timeline,
        List<ScenarioCheck> checks,
        Dictionary<string, double> scenarioMetrics,
        List<string> failures)
    {
        ScenarioDescriptor scenario = ScenarioDescriptor.Resolve(options.Scenario);
        await SetupOrphanedFilesAsync(options, target, api);
        long expected = ExpectedOrphanCount(options, target);
        DateTimeOffset scenarioStartedAt = DateTimeOffset.UtcNow;
        long beforeDownloads = 0;
        long afterDownloads = 0;
        long beforeOrphan = 0;
        long afterOrphan = 0;

        for (int iteration = 1; iteration <= options.Repeat; iteration++)
        {
            for (int index = 0; index < options.ClientInstances; index++)
            {
                FilesOptions files = FilesHelperRunner.BuildOptions(options, target.DataRoot, FilesLayout.Orphaned, index, options.ClientInstances);
                await target.RunFilesHelperAsync(files);
            }

            await Task.Delay(TimeSpan.FromSeconds(OrphanGraceSeconds));
            Dictionary<long, long> before = await CountOrphanDirectoriesAsync(options, target, "downloads");
            Dictionary<long, long> beforeOrphaned = await CountOrphanDirectoriesAsync(options, target, "orphaned");
            beforeDownloads = before[-1];
            beforeOrphan = beforeOrphaned[-1];

            StressRunMetrics run = await RunOnceAsync(options, scenario, api, target, databaseProbe, iteration, timeline, failures);
            runs.Add(run);

            Dictionary<long, long> after = await CountOrphanDirectoriesAsync(options, target, "downloads");
            Dictionary<long, long> afterOrphaned = await CountOrphanDirectoriesAsync(options, target, "orphaned");
            afterDownloads = after[-1];
            afterOrphan = afterOrphaned[-1];

            if (failures.Count > 0)
            {
                break;
            }
        }

        long moved = beforeDownloads - afterDownloads;
        long arrived = afterOrphan - beforeOrphan;
        long events = await WaitForCountAsync(
            () => databaseProbe.CountEventsByTypeAsync("orphanedfilemoved", scenarioStartedAt),
            expected * options.Repeat,
            TimeSpan.FromSeconds(60));

        AddCheck(checks, failures, "orphaned-files-expected", expected > 0,
            $"expectedOrphans={expected} entries={options.DiskEntries} torrents={options.TorrentCount}");
        AddCheck(checks, failures, "orphaned-files-moved",
            ScenarioExpectations.OrphansMoved(beforeDownloads, afterDownloads, expected),
            $"expected={expected} before={beforeDownloads} after={afterDownloads} moved={moved}");
        AddCheck(checks, failures, "orphaned-files-destinations", arrived == expected,
            $"expected={expected} before={beforeOrphan} after={afterOrphan} arrived={arrived}");
        AddCheck(checks, failures, "orphaned-files-events", events == expected * options.Repeat,
            $"expected={expected * options.Repeat} actual={events}");

        scenarioMetrics["orphanedExpected"] = expected;
        scenarioMetrics["orphanedMoved"] = moved;
        scenarioMetrics["orphanedEntriesBefore"] = beforeDownloads;
        scenarioMetrics["orphanedEntriesAfter"] = afterDownloads;
    }

    private static async Task RunHardlinksScenarioAsync(
        DriverOptions options,
        AppApiClient api,
        IStressTarget target,
        DatabaseMetricsProbe databaseProbe,
        MockAdminClient mockAdmin,
        List<StressRunMetrics> runs,
        List<MemoryTimelinePoint> timeline,
        List<ScenarioCheck> checks,
        Dictionary<string, double> scenarioMetrics,
        List<string> failures)
    {
        ScenarioDescriptor scenario = ScenarioDescriptor.Resolve(options.Scenario);
        await SetupHardlinksAsync(options, target, api);
        FilesOptions filesOptions = FilesHelperRunner.BuildOptions(options, target.DataRoot, FilesLayout.Hardlinks);
        await target.RunFilesHelperAsync(filesOptions);
        DateTimeOffset scenarioStartedAt = DateTimeOffset.UtcNow;
        for (int iteration = 1; iteration <= options.Repeat; iteration++)
        {
            StressRunMetrics run = await RunOnceAsync(options, scenario, api, target, databaseProbe, iteration, timeline, failures);
            runs.Add(run);
            if (failures.Count > 0)
            {
                break;
            }
        }

        TorrentDataGenerator generator = StressTorrentRules.CreateGenerator(options);
        HashSet<long> completed = generator.GenerateTorrents()
            .Where(torrent => torrent.IsCompleted)
            .Select(torrent => torrent.Index)
            .ToHashSet();
        Dictionary<long, string> hashByIndex = generator.GenerateTorrents()
            .ToDictionary(torrent => torrent.Index, torrent => torrent.Hash, EqualityComparer<long>.Default);
        FilePlan plan = FilesRunner.CreateHardLinkPlan(filesOptions);
        List<long> withoutLinks = plan.TorrentsWithoutHardLinks()
            .Where(completed.Contains)
            .ToList();
        HashSet<string> expectedHashes = withoutLinks
            .Select(index => hashByIndex[index])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        long expectedTotal = expectedHashes.Count * options.Repeat;
        IReadOnlyList<CategoryChange> changes = await WaitForCategoryChangesAsync(mockAdmin, expectedTotal, TimeSpan.FromSeconds(30));
        List<CategoryChange> categoryChanges = changes
            .Where(change => !change.IsTag && string.Equals(change.Category, UnlinkedTargetCategory, StringComparison.OrdinalIgnoreCase))
            .ToList();
        HashSet<string> actualHashes = categoryChanges
            .Select(change => change.Hash)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        AddCheck(checks, failures, "hardlinks-expected-share",
            withoutLinks.Count > 0 && withoutLinks.Count < completed.Count,
            $"withoutLinks={withoutLinks.Count} completed={completed.Count}");
        AddCheck(checks, failures, "hardlinks-category-changes",
            ScenarioExpectations.CategoryChangesMatch(expectedHashes, categoryChanges, UnlinkedTargetCategory, options.Repeat),
            $"expected={expectedTotal} actual={categoryChanges.Count} expectedHashes={expectedHashes.Count} actualHashes={actualHashes.Count}");

        scenarioMetrics["hardlinksExpected"] = expectedTotal;
        scenarioMetrics["hardlinksChanged"] = categoryChanges.Count;
        scenarioMetrics["hardlinksCompleted"] = completed.Count;
    }

    private static async Task<IReadOnlyList<CategoryChange>> WaitForCategoryChangesAsync(
        MockAdminClient mockAdmin,
        long expected,
        TimeSpan timeout)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + timeout;
        IReadOnlyList<CategoryChange> changes = await mockAdmin.GetCategoryChangesAsync();
        while (changes.Count < expected && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(250);
            changes = await mockAdmin.GetCategoryChangesAsync();
        }

        return changes;
    }

    private static async Task RunIdleScenarioAsync(
        DriverOptions options,
        AppApiClient api,
        IStressTarget target,
        DatabaseMetricsProbe databaseProbe,
        List<StressRunMetrics> runs,
        List<MemoryTimelinePoint> timeline,
        List<ScenarioCheck> checks,
        Dictionary<string, double> scenarioMetrics,
        List<string> failures)
    {
        ScenarioDescriptor scenario = ScenarioDescriptor.Resolve(options.Scenario);
        await SetupIdleAsync(options, scenario, api);

        List<MemoryTimelinePoint> runTimeline = [];
        await target.ResetPeakAsync();
        DateTimeOffset startedAt = DateTimeOffset.UtcNow;
        Stopwatch clock = Stopwatch.StartNew();
        MemoryTimelinePoint? startPoint = await target.TrySampleOnceAsync(clock);
        if (startPoint is not null)
        {
            runTimeline.Add(startPoint);
        }

        long baselineAnon = startPoint?.AnonBytes ?? await target.ReadAnonBytesAsync();
        long cpuStartUsec = await target.ReadCpuUsageUsecAsync();
        long? dbSizeBefore = await databaseProbe.ReadDatabaseSizeBytesAsync();
        long jobRunsBefore = (await databaseProbe.ReadEventTableCountsAsync()).GetValueOrDefault("job_runs");

        await target.SampleForAsync(options.IdleSeconds * 1000, options.SampleIntervalMs, clock, runTimeline);
        long jobRunsAfter = (await databaseProbe.ReadEventTableCountsAsync()).GetValueOrDefault("job_runs");
        long cpuEndUsec = await target.ReadCpuUsageUsecAsync();
        long idleDurationMs = clock.ElapsedMilliseconds;
        long? dbSizeAfter = await databaseProbe.ReadDatabaseSizeBytesAsync();
        long? peakOverride = await target.ReadPeakMemoryBytesAsync();
        clock.Stop();

        StressRunMetrics run = CreateRunMetrics(
            1, baselineAnon, runTimeline, idleDurationMs, (cpuEndUsec - cpuStartUsec + 500) / 1000, dbSizeBefore, dbSizeAfter, null, startedAt, peakOverride);
        runs.Add(run);
        foreach (MemoryTimelinePoint point in runTimeline)
        {
            timeline.Add(point with { Run = 1 });
        }

        JsonNode downloadClientConfig = await api.GetJsonAsync("/api/configuration/download_client");
        int clients = downloadClientConfig["clients"]?.AsArray().Count ?? 0;
        JsonNode arrConfig = await api.GetJsonAsync($"/api/configuration/{scenario.ArrType}");
        int arrInstances = arrConfig["instances"]?.AsArray().Count ?? 0;
        bool healthy = await api.GetStatusCodeAsync("/health") == 200;

        AddCheck(checks, failures, "idle-instances-configured",
            clients == options.ClientInstances && arrInstances == options.ArrInstances,
            $"expectedClients={options.ClientInstances} actualClients={clients} expectedInstances={options.ArrInstances} actualInstances={arrInstances}");
        AddCheck(checks, failures, "idle-sampled", idleDurationMs >= options.IdleSeconds * 1000,
            $"expectedMs={options.IdleSeconds * 1000} actualMs={idleDurationMs}");
        AddCheck(checks, failures, "idle-healthy", healthy, $"status={(healthy ? "healthy" : "unhealthy")}");
        AddCheck(checks, failures, "idle-jobs-disabled", jobRunsAfter == jobRunsBefore,
            $"jobRunsBefore={jobRunsBefore} jobRunsAfter={jobRunsAfter}");

        scenarioMetrics["idleSeconds"] = options.IdleSeconds;
        scenarioMetrics["idleJobRunsDelta"] = jobRunsAfter - jobRunsBefore;
        scenarioMetrics["idleMemoryStartBytes"] = runTimeline.Count > 0 ? runTimeline[0].AnonBytes : baselineAnon;
        scenarioMetrics["idleMemoryEndBytes"] = runTimeline.Count > 0 ? runTimeline[^1].AnonBytes : baselineAnon;
        scenarioMetrics["idleMemoryGrowthBytes"] = scenarioMetrics["idleMemoryEndBytes"] - scenarioMetrics["idleMemoryStartBytes"];
    }

    private static async Task RunLongRunScenarioAsync(
        DriverOptions options,
        AppApiClient api,
        IStressTarget target,
        DatabaseMetricsProbe databaseProbe,
        List<StressRunMetrics> runs,
        List<MemoryTimelinePoint> timeline,
        List<ScenarioCheck> checks,
        Dictionary<string, double> scenarioMetrics,
        List<string> failures,
        Dictionary<string, long> eventsBefore,
        Dictionary<string, long> eventsAfter)
    {
        ScenarioDescriptor scenario = ScenarioDescriptor.Resolve(options.Scenario);
        await SetupLongRunAsync(options, scenario, api);

        foreach (KeyValuePair<string, long> pair in await databaseProbe.ReadEventTableCountsAsync())
        {
            eventsBefore[pair.Key] = pair.Value;
        }

        List<MemoryTimelinePoint> runTimeline = [];
        await target.ResetPeakAsync();
        DateTimeOffset startedAt = DateTimeOffset.UtcNow;
        Stopwatch clock = Stopwatch.StartNew();
        MemoryTimelinePoint? startPoint = await target.TrySampleOnceAsync(clock);
        if (startPoint is not null)
        {
            runTimeline.Add(startPoint);
        }

        long baselineAnon = startPoint?.AnonBytes ?? await target.ReadAnonBytesAsync();
        long cpuStartUsec = await target.ReadCpuUsageUsecAsync();
        long? dbSizeBefore = await databaseProbe.ReadDatabaseSizeBytesAsync();

        long durationMs = options.LongRunMinutes * 60L * 1000L;
        long nextPageAtMs = 60_000;
        int pageRequests = 0;
        int pageErrors = 0;
        ApiPageEndpoint[] endpoints = ApiPageEndpoints();

        async Task RunPageRoundAsync()
        {
            foreach (ApiPageEndpoint endpoint in endpoints)
            {
                int status = await api.GetStatusCodeAsync(endpoint.Path);
                pageRequests++;
                if (status != 200)
                {
                    pageErrors++;
                }
            }

            nextPageAtMs += 60_000;
        }

        while (clock.ElapsedMilliseconds < durationMs)
        {
            MemoryTimelinePoint? point = await target.TrySampleOnceAsync(clock);
            if (point is not null)
            {
                runTimeline.Add(point);
            }

            if (IsPageRoundDue(clock.ElapsedMilliseconds, nextPageAtMs, durationMs))
            {
                await RunPageRoundAsync();
            }

            long remaining = durationMs - clock.ElapsedMilliseconds;
            if (remaining <= 0)
            {
                break;
            }

            await Task.Delay((int)Math.Min(options.SampleIntervalMs, remaining));
        }

        if (IsPageRoundDue(clock.ElapsedMilliseconds, nextPageAtMs, durationMs))
        {
            await RunPageRoundAsync();
        }

        MemoryTimelinePoint? finalPoint = await target.TrySampleOnceAsync(clock);
        if (finalPoint is not null)
        {
            runTimeline.Add(finalPoint);
        }

        long cpuEndUsec = await target.ReadCpuUsageUsecAsync();
        long durationActualMs = clock.ElapsedMilliseconds;
        long? dbSizeAfter = await databaseProbe.ReadDatabaseSizeBytesAsync();
        long? peakOverride = await target.ReadPeakMemoryBytesAsync();
        clock.Stop();

        foreach (KeyValuePair<string, long> pair in await databaseProbe.ReadEventTableCountsAsync())
        {
            eventsAfter[pair.Key] = pair.Value;
        }

        StressRunMetrics run = CreateRunMetrics(
            1, baselineAnon, runTimeline, durationActualMs, (cpuEndUsec - cpuStartUsec + 500) / 1000, dbSizeBefore, dbSizeAfter, null, startedAt, peakOverride);
        runs.Add(run);
        foreach (MemoryTimelinePoint point in runTimeline)
        {
            timeline.Add(point with { Run = 1 });
        }

        LongRunMemorySummary memory = LongRunMemoryCalculator.Calculate(runTimeline);
        scenarioMetrics["longRunMinutes"] = options.LongRunMinutes;
        scenarioMetrics["longRunMemoryStartBytes"] = memory.StartBytes;
        scenarioMetrics["longRunMemoryAfter10MinutesBytes"] = memory.AfterTenMinutesBytes;
        scenarioMetrics["longRunMemoryEndBytes"] = memory.EndBytes;
        scenarioMetrics["longRunMemoryGrowthPerHourSecondHalf"] = memory.GrowthPerHourSecondHalf;
        scenarioMetrics["longRunPageRequests"] = pageRequests;
        scenarioMetrics["longRunPageErrors"] = pageErrors;

        AddCheck(checks, failures, "long-run-api-pages", pageRequests > 0 && pageErrors == 0,
            $"requests={pageRequests} errors={pageErrors}");
        AddCheck(checks, failures, "long-run-sampled", durationActualMs >= durationMs,
            $"expectedMs={durationMs} actualMs={durationActualMs}");

        Dictionary<string, TimeSpan> jobIntervals = new(StringComparer.Ordinal)
        {
            ["QueueCleaner"] = TimeSpan.FromMinutes(5),
            ["MalwareBlocker"] = TimeSpan.FromSeconds(5),
            ["DownloadCleaner"] = TimeSpan.FromMinutes(5),
            ["Seeker"] = TimeSpan.FromMinutes(10),
            ["CustomFormatScoreSyncer"] = TimeSpan.FromMinutes(30),
        };
        Dictionary<string, IReadOnlyList<JobRunSnapshot>> runsByType = new(StringComparer.Ordinal);
        foreach (string jobType in jobIntervals.Keys)
        {
            runsByType[jobType] = await databaseProbe.ReadJobRunsSinceAsync(jobType, startedAt);
        }

        IReadOnlyList<string> failedJobs = ScenarioExpectations.LongRunJobFailures(
            jobIntervals, runsByType, startedAt, startedAt.AddMilliseconds(durationActualMs));
        AddCheck(checks, failures, "long-run-jobs-ran", failedJobs.Count == 0,
            $"failed={string.Join(",", failedJobs)}");
    }

    private static async Task RunAllFeaturesScenarioAsync(
        DriverOptions options,
        AppApiClient api,
        IStressTarget target,
        DatabaseMetricsProbe databaseProbe,
        MockAdminClient mockAdmin,
        List<StressRunMetrics> runs,
        List<MemoryTimelinePoint> timeline,
        List<ScenarioCheck> checks,
        Dictionary<string, double> scenarioMetrics,
        List<string> failures,
        Dictionary<string, double> jobDurations)
    {
        ScenarioDescriptor scenario = ScenarioDescriptor.Resolve(options.Scenario);
        Guid[] instanceIds = await SetupAllFeaturesAsync(options, target, scenario, api);
        bool withDownloadCleaner = options.Features.Contains(AllFeaturesFeature.DownloadCleaner);
        long expectedOrphans = 0;
        Dictionary<long, long> beforeDownloads = [];
        Dictionary<long, long> beforeOrphaned = [];
        if (withDownloadCleaner)
        {
            expectedOrphans = ExpectedOrphanCount(options, target);
            beforeDownloads = await CountOrphanDirectoriesAsync(options, target, "downloads");
            beforeOrphaned = await CountOrphanDirectoriesAsync(options, target, "orphaned");
        }

        List<MemoryTimelinePoint> runTimeline = [];
        await target.ResetPeakAsync();
        DateTimeOffset startedAt = DateTimeOffset.UtcNow;
        long baselineAnon = await target.ReadAnonBytesAsync();
        long cpuStartUsec = await target.ReadCpuUsageUsecAsync();
        long? dbSizeBefore = await databaseProbe.ReadDatabaseSizeBytesAsync();
        Stopwatch clock = Stopwatch.StartNew();

        List<(string JobType, Func<Task> Trigger)> jobs = [];
        foreach (AllFeaturesFeature feature in options.Features)
        {
            jobs.Add(feature switch
            {
                AllFeaturesFeature.QueueCleaner => ("QueueCleaner", () => api.TriggerJobAsync("QueueCleaner")),
                AllFeaturesFeature.MalwareBlocker => ("MalwareBlocker", () => api.TriggerJobAsync("MalwareBlocker")),
                AllFeaturesFeature.DownloadCleaner => ("DownloadCleaner", () => api.TriggerJobAsync("DownloadCleaner")),
                AllFeaturesFeature.Seeker => ("Seeker", () => api.TriggerJobAsync("Seeker")),
                AllFeaturesFeature.CustomFormatScoreSync => ("CustomFormatScoreSyncer", () => api.UpdateSeekerConfigAsync(
                    BuildSeekerRequest(instanceIds, searchEnabled: true, proactiveSearchEnabled: true, useCustomFormatScore: true, useCutoff: false))),
                _ => throw new InvalidOperationException($"unhandled feature {feature}"),
            });
        }

        foreach ((string jobType, Func<Task> trigger) in jobs)
        {
            long? durationMs = await TriggerAndWaitAsync(
                options, api, target, databaseProbe, jobType, trigger, 1, clock, runTimeline, failures);
            jobDurations[jobType] = durationMs ?? 0;
            if (failures.Count > 0)
            {
                break;
            }
        }

        long jobWallMs = clock.ElapsedMilliseconds;
        long cpuEndUsec = await target.ReadCpuUsageUsecAsync();
        await target.SampleForAsync(SettleSeconds * 1000, options.SampleIntervalMs, clock, runTimeline);
        long? dbSizeAfter = await databaseProbe.ReadDatabaseSizeBytesAsync();
        long? peakOverride = await target.ReadPeakMemoryBytesAsync();
        clock.Stop();

        StressRunMetrics run = CreateRunMetrics(
            1, baselineAnon, runTimeline, jobWallMs, (cpuEndUsec - cpuStartUsec + 500) / 1000, dbSizeBefore, dbSizeAfter, null, startedAt, peakOverride);
        runs.Add(run);
        foreach (MemoryTimelinePoint point in runTimeline)
        {
            timeline.Add(point with { Run = 1 });
        }

        DateTimeOffset scenarioStartedAt = startedAt;

        if (options.Features.Contains(AllFeaturesFeature.QueueCleaner))
        {
            TorrentDataGenerator generator = StressTorrentRules.CreateGenerator(options);
            int effective = StressTorrentRules.EffectiveQueueItems(options);
            int stalledItems = generator.GenerateTorrents()
                .Count(torrent => torrent.Index < effective && torrent.Profile is TorrentLoadProfile.StalledDownloading);
            int slowItems = generator.GenerateTorrents()
                .Count(torrent => torrent.Index < effective && torrent.Profile is TorrentLoadProfile.SlowDownloading);
            long stalledStrikes = await databaseProbe.CountStrikesAsync("stalled", scenarioStartedAt);
            long slowStrikes = await databaseProbe.CountStrikesAsync("slowspeed", scenarioStartedAt);

            AddCheck(checks, failures, "all-features-queue-strikes",
                ScenarioExpectations.StrikesMatch(stalledStrikes, stalledItems)
                    && ScenarioExpectations.StrikesMatch(slowStrikes, slowItems),
                $"expectedStalled={stalledItems} actualStalled={stalledStrikes} expectedSlow={slowItems} actualSlow={slowStrikes}");
            scenarioMetrics["allFeaturesQueueStrikesStalled"] = stalledStrikes;
            scenarioMetrics["allFeaturesQueueStrikesSlow"] = slowStrikes;
        }

        if (options.Features.Contains(AllFeaturesFeature.MalwareBlocker))
        {
            TorrentDataGenerator generator = StressTorrentRules.CreateGenerator(options);
            int effective = StressTorrentRules.EffectiveQueueItems(options);
            int blockedTorrents = StressTorrentRules.CountBlockedTorrents(generator, effective);
            long marked = await databaseProbe.CountEventsByTypeAsync("downloadmarkedfordeletion", scenarioStartedAt);
            long deleted = await WaitForCountAsync(
                () => databaseProbe.CountEventsByTypeAsync("queueitemdeleted", scenarioStartedAt),
                blockedTorrents,
                TimeSpan.FromSeconds(60));

            AddCheck(checks, failures, "all-features-malware-blocked",
                blockedTorrents > 0 && marked == blockedTorrents && deleted == blockedTorrents,
                $"expected={blockedTorrents} marked={marked} deleted={deleted}");
            scenarioMetrics["allFeaturesMalwareBlocked"] = deleted;
        }

        if (withDownloadCleaner)
        {
            Dictionary<long, long> afterDownloads = await CountOrphanDirectoriesAsync(options, target, "downloads");
            Dictionary<long, long> afterOrphaned = await CountOrphanDirectoriesAsync(options, target, "orphaned");
            long movedOrphans = beforeDownloads[-1] - afterDownloads[-1];
            long arrivedOrphans = afterOrphaned[-1] - beforeOrphaned[-1];

            AddCheck(checks, failures, "all-features-orphans-moved",
                expectedOrphans > 0 && movedOrphans == expectedOrphans && arrivedOrphans == expectedOrphans,
                $"expected={expectedOrphans} moved={movedOrphans} arrived={arrivedOrphans}");
            scenarioMetrics["allFeaturesOrphansMoved"] = movedOrphans;
        }

        if (options.Features.Contains(AllFeaturesFeature.Seeker))
        {
            long searches = await databaseProbe.CountEventsByTypeAsync("searchtriggered", scenarioStartedAt);
            AddCheck(checks, failures, "all-features-seeker-searches", searches > 0, $"searches={searches}");
            scenarioMetrics["allFeaturesSearches"] = searches;
        }

        if (options.Features.Contains(AllFeaturesFeature.CustomFormatScoreSync))
        {
            long syncedScores = await databaseProbe.CountSyncedScoresAsync(scenarioStartedAt);
            AddCheck(checks, failures, "all-features-cfsync-scores", syncedScores > 0, $"syncedScores={syncedScores}");
            scenarioMetrics["allFeaturesSyncedScores"] = syncedScores;
        }

        AddCheck(checks, failures, "all-features-job-durations",
            jobDurations.Count == jobs.Count,
            $"jobs={string.Join(",", jobDurations.Keys.OrderBy(key => key, StringComparer.Ordinal))}");
    }

    private static async Task<long?> TriggerAndWaitAsync(
        DriverOptions options,
        AppApiClient api,
        IStressTarget target,
        DatabaseMetricsProbe databaseProbe,
        string jobType,
        Func<Task> trigger,
        int iteration,
        Stopwatch clock,
        List<MemoryTimelinePoint> timeline,
        List<string> failures)
    {
        JobRunSnapshot? baselineRun = await TryReadLatestJobRunAsync(databaseProbe, jobType);
        DateTimeOffset triggeredAt = DateTimeOffset.UtcNow;
        await trigger();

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
            await target.SampleUntilAsync(IsJobDoneAsync, options.SampleIntervalMs, clock);
        foreach (MemoryTimelinePoint point in passTimeline)
        {
            timeline.Add(point with { Run = iteration });
        }

        if (waitState is JobRunWaitState.Completed)
        {
            if (latestRun?.CompletedAt is not null)
            {
                return (long)Math.Round((latestRun.CompletedAt.Value - latestRun.StartedAt).TotalMilliseconds);
            }

            return await databaseProbe.ReadJobDurationMsAsync(jobType, triggeredAt);
        }

        if (waitState is JobRunWaitState.TimedOut)
        {
            failures.Add($"job {jobType} did not complete within {options.MaxWaitSeconds}s");
        }
        else if (waitState is JobRunWaitState.NeverStarted)
        {
            failures.Add($"job {jobType} did not start within {NoStartGraceSeconds}s");
        }
        else if (waitState is JobRunWaitState.Failed)
        {
            failures.Add($"job {jobType} failed: {latestRun?.ErrorMessage ?? "unknown error"}");
        }

        return null;
    }

    private static StressRunMetrics CreateRunMetrics(
        int iteration,
        long baselineAnonBytes,
        IReadOnlyList<MemoryTimelinePoint> runTimeline,
        long durationMs,
        long cpuMs,
        long? databaseSizeBeforeBytes,
        long? databaseSizeAfterBytes,
        long? jobDurationMs,
        DateTimeOffset startedAtUtc,
        long? peakOverrideBytes)
    {
        MemoryTimelinePoint? lastPoint = runTimeline.Count > 0 ? runTimeline[^1] : null;
        long peakAnon = runTimeline.Count > 0 ? runTimeline.Max(point => point.AnonBytes) : 0;
        long peakCurrent = runTimeline.Count > 0 ? runTimeline.Max(point => point.CurrentBytes) : 0;
        long peakFile = runTimeline.Count > 0 ? runTimeline.Max(point => point.FileBytes) : 0;
        if (peakOverrideBytes is not null)
        {
            peakAnon = Math.Max(peakAnon, peakOverrideBytes.Value);
            peakCurrent = Math.Max(peakCurrent, peakOverrideBytes.Value);
        }

        return new StressRunMetrics(
            iteration,
            peakAnon,
            baselineAnonBytes,
            peakCurrent,
            peakFile,
            lastPoint?.AnonBytes ?? 0,
            lastPoint?.CurrentBytes ?? 0,
            lastPoint?.FileBytes ?? 0,
            durationMs,
            jobDurationMs,
            Math.Max(0, cpuMs),
            databaseSizeBeforeBytes,
            databaseSizeAfterBytes,
            startedAtUtc);
    }

    public static bool IsPageRoundDue(long elapsedMs, long nextPageAtMs, long durationMs)
    {
        return elapsedMs >= nextPageAtMs && nextPageAtMs <= durationMs;
    }

    private static ApiPageEndpoint[] ApiPageEndpoints() =>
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

    private static async Task RunApiPagesScenarioAsync(
        DriverOptions options,
        AppApiClient api,
        IStressTarget target,
        List<ScenarioCheck> checks,
        Dictionary<string, double> scenarioMetrics,
        List<string> failures)
    {
        ApiPageEndpoint[] endpoints = ApiPageEndpoints();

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

        long cpuStartUsec = await target.ReadCpuUsageUsecAsync();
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
        long cpuEndUsec = await target.ReadCpuUsageUsecAsync();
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
        IStressTarget target,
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

        DateTimeOffset startedAt = await target.RestartAsync();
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

    public static double? ComputeInitialStartupMs(
        DateTimeOffset driverStartedAt,
        DateTimeOffset appStartedAt,
        HealthWaitResult health)
    {
        if (health.FirstCheckSucceeded && appStartedAt < driverStartedAt)
        {
            return null;
        }

        return Math.Max(0, (health.HealthyAt - appStartedAt).TotalMilliseconds);
    }

    private static async Task RunStartupScenarioAsync(
        DriverOptions options,
        IStressTarget target,
        AppApiClient api,
        DatabaseMetricsProbe databaseProbe,
        List<ScenarioCheck> checks,
        Dictionary<string, double> scenarioMetrics,
        List<string> failures)
    {
        DateTimeOffset startedAt = await target.RestartAsync();
        DateTimeOffset healthyAt = await api.WaitForHealthAsync(TimeSpan.FromMinutes(3), 25);
        double startupMs = Math.Max(0, (healthyAt - startedAt).TotalMilliseconds);
        long events = await databaseProbe.CountEventsTotalAsync();

        TimeSpan untilOneMinute = startedAt.AddSeconds(60) - DateTimeOffset.UtcNow;
        if (untilOneMinute > TimeSpan.Zero)
        {
            await Task.Delay(untilOneMinute);
        }

        long memoryAfterOneMinute = await target.ReadAnonBytesAsync();

        scenarioMetrics["startupMs"] = startupMs;
        scenarioMetrics["startupMemoryAfterOneMinuteBytes"] = memoryAfterOneMinute;
        AddCheck(checks, failures, "startup-healthy", healthyAt >= startedAt,
            $"startupMs={startupMs:0.##} startedAt={startedAt:O} healthyAt={healthyAt:O}");
        AddCheck(checks, failures, "startup-seeded-database", events > 0, $"events={events}");
        AddCheck(checks, failures, "startup-memory-after-one-minute", memoryAfterOneMinute > 0,
            $"memoryAfterOneMinuteBytes={memoryAfterOneMinute}");
    }

    public static string? GetSkipReason(
        DownloadClientTypeName client,
        ScenarioKind kind,
        IReadOnlyList<AllFeaturesFeature>? features = null)
    {
        string clientName = client.ToString();
        return kind switch
        {
            ScenarioKind.QueueCleaner => QueueCleanerSkip(client, clientName),
            ScenarioKind.MalwareBlocker or ScenarioKind.MalwareBlockerPatterns => MalwareBlockerSkip(client, clientName),
            ScenarioKind.DownloadCleaner => DownloadCleanerSkip(client, clientName),
            ScenarioKind.OrphanedFiles when !client.SupportsCapability(DownloadClientCapability.OrphanClaims) =>
                $"{clientName} cannot report claimed paths",
            ScenarioKind.Hardlinks when client != DownloadClientTypeName.qBittorrent =>
                $"{clientName} is skipped; hardlinks uses qBittorrent category changes",
            ScenarioKind.AllFeatures => AllFeaturesSkip(client, clientName, features ?? AllFeaturesSelection.All),
            ScenarioKind.LongRun when !client.SupportsCapability(DownloadClientCapability.QueueCheck) =>
                $"{clientName} has no queue check",
            ScenarioKind.LongRun when !client.SupportsCapability(DownloadClientCapability.FileBlocking) =>
                $"{clientName} has no file blocking",
            ScenarioKind.LongRun when !client.SupportsCapability(DownloadClientCapability.SeedingCleanup) =>
                $"{clientName} has no seeding rules",
            ScenarioKind.LongRun when client is DownloadClientTypeName.Sabnzbd =>
                "SABnzbd has no per-item stall or slow rules",
            ScenarioKind.LongRun when client is DownloadClientTypeName.Amule =>
                "aMule has one file name per download, not a file list",
            ScenarioKind.LongRun when client != DownloadClientTypeName.qBittorrent =>
                $"{clientName} is skipped; long-run mock state mutation uses qBittorrent",
            _ => null,
        };
    }

    private static string? QueueCleanerSkip(DownloadClientTypeName client, string clientName)
    {
        if (!client.SupportsCapability(DownloadClientCapability.QueueCheck))
        {
            return $"{clientName} has no queue check";
        }

        return client is DownloadClientTypeName.Sabnzbd
            ? "SABnzbd has no per-item stall or slow rules"
            : null;
    }

    private static string? MalwareBlockerSkip(DownloadClientTypeName client, string clientName)
    {
        if (!client.SupportsCapability(DownloadClientCapability.FileBlocking))
        {
            return $"{clientName} has no file blocking";
        }

        if (client is DownloadClientTypeName.Sabnzbd)
        {
            return "SABnzbd scans completed files on disk, the mock serves no files";
        }

        return client is DownloadClientTypeName.Amule
            ? "aMule has one file name per download, not a file list"
            : null;
    }

    private static string? DownloadCleanerSkip(DownloadClientTypeName client, string clientName)
    {
        if (!client.SupportsCapability(DownloadClientCapability.SeedingCleanup))
        {
            return $"{clientName} has no seeding rules";
        }

        return client.SupportsCapability(DownloadClientCapability.OrphanClaims)
            ? null
            : $"{clientName} cannot report claimed paths";
    }

    private static string? AllFeaturesSkip(
        DownloadClientTypeName client,
        string clientName,
        IReadOnlyList<AllFeaturesFeature> features)
    {
        if (features.Contains(AllFeaturesFeature.QueueCleaner))
        {
            string? reason = QueueCleanerSkip(client, clientName);
            if (reason is not null)
            {
                return reason;
            }
        }

        if (features.Contains(AllFeaturesFeature.MalwareBlocker))
        {
            string? reason = MalwareBlockerSkip(client, clientName);
            if (reason is not null)
            {
                return reason;
            }
        }

        if (features.Contains(AllFeaturesFeature.DownloadCleaner))
        {
            string? reason = DownloadCleanerSkip(client, clientName);
            if (reason is not null)
            {
                return reason;
            }
        }

        return null;
    }

    private static string ClientName(DownloadClientTypeName client)
    {
        return client == DownloadClientTypeName.qBittorrent
            ? "stress-qbit"
            : $"stress-{client.ToString().ToLowerInvariant()}";
    }

    private static async Task<int> WriteSkippedAsync(
        DriverOptions options,
        ScenarioDescriptor scenario,
        string reason,
        IStressTarget target)
    {
        long? appSize = await TryReadAppSizeAsync(target);
        ContainerStressReport report = new(
            scenario.Name,
            scenario.ArrType,
            options.Items,
            options.EpisodesPerSeries,
            options.QueueItems,
            options.Seed,
            1,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            DateTimeOffset.UtcNow,
            [],
            new Dictionary<string, MetricStatistics>(),
            new Dictionary<string, double>(),
            [],
            [],
            reason,
            options.LogLevel,
            Target: target.Name,
            MemoryMeasurement: target.MemoryMeasurement,
            AppSizeBytes: appSize);
        await ContainerReportWriter.WriteAsync(options.OutputDir, report, []);
        return 0;
    }

    private static async Task<long?> TryReadAppSizeAsync(IStressTarget target)
    {
        try
        {
            return await target.ReadAppSizeBytesAsync();
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync($"warning: could not read app size: {ex.Message}");
            return null;
        }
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
        IStressTarget target,
        string logLevel,
        ScenarioDescriptor scenario,
        List<StressRunMetrics> runs,
        DateTimeOffset startedAt,
        List<MemoryTimelinePoint> timeline,
        Dictionary<string, double> scenarioMetrics,
        List<ScenarioCheck> checks,
        List<string> failures,
        Dictionary<string, double> jobDurations,
        Dictionary<string, long> eventsBefore,
        Dictionary<string, long> eventsAfter,
        double? initialStartupMs)
    {
        string? gitSha = await target.TryReadRevisionAsync();
        long? appSizeBytes = await TryReadAppSizeAsync(target);
        double? startupMs = scenarioMetrics.TryGetValue("startupMs", out double scenarioStartupMs)
            ? scenarioStartupMs
            : initialStartupMs;
        long? memoryAfterOneMinute = scenarioMetrics.TryGetValue("startupMemoryAfterOneMinuteBytes", out double oneMinuteBytes)
            ? (long)Math.Round(oneMinuteBytes)
            : null;
        ContainerStressReport report = BuildReport(
            options,
            target,
            logLevel,
            scenario,
            runs,
            startedAt,
            scenarioMetrics,
            checks,
            failures,
            gitSha,
            jobDurations,
            eventsBefore,
            eventsAfter,
            appSizeBytes,
            startupMs,
            memoryAfterOneMinute);
        await ContainerReportWriter.WriteAsync(options.OutputDir, report, timeline);
        foreach (string failure in failures)
        {
            await Console.Error.WriteLineAsync($"failure: {failure}");
        }

        return failures.Count == 0 ? 0 : 1;
    }

    public static ContainerStressReport BuildReport(
        DriverOptions options,
        IStressTarget target,
        string logLevel,
        ScenarioDescriptor scenario,
        List<StressRunMetrics> runs,
        DateTimeOffset startedAt,
        Dictionary<string, double> scenarioMetrics,
        List<ScenarioCheck> checks,
        List<string> failures,
        string? gitSha,
        Dictionary<string, double> jobDurations,
        Dictionary<string, long> eventsBefore,
        Dictionary<string, long> eventsAfter,
        long? appSizeBytes,
        double? startupMs,
        long? memoryAfterOneMinute)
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
            first?.PeakAnonBytes,
            first?.BaselineAnonBytes,
            first?.PeakCurrentBytes,
            first?.PeakFileBytes,
            first?.SettledAnonBytes,
            first?.DurationMs,
            first?.JobDurationMs,
            first?.CpuTimeMs,
            first?.DatabaseSizeBeforeBytes,
            first?.DatabaseSizeAfterBytes,
            gitSha,
            startedAt,
            runs,
            MetricAggregator.Aggregate(runs),
            scenarioMetrics,
            checks,
            failures,
            null,
            logLevel,
            jobDurations.Count > 0 ? jobDurations : null,
            eventsBefore.Count > 0 ? eventsBefore : null,
            eventsAfter.Count > 0 ? eventsAfter : null,
            target.Name,
            target.MemoryMeasurement,
            appSizeBytes,
            startupMs,
            memoryAfterOneMinute);
    }
}
