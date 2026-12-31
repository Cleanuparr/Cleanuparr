using System.Collections.Specialized;
using Cleanuparr.Api.Jobs;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Cleanuparr.Persistence.Models.Configuration.BlacklistSync;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Cleanuparr.Persistence.Models.Configuration.MalwareBlocker;
using Cleanuparr.Persistence.Models.Configuration.QueueCleaner;
using Cleanuparr.Persistence.Models.Configuration.Seeker;
using Cleanuparr.Shared.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Quartz;
using Quartz.Impl;
using Shouldly;
using Xunit;

namespace Cleanuparr.Api.Tests.Jobs;

public sealed class BackgroundJobManagerExpiredCronTests : IAsyncLifetime
{
    private static readonly string[] OtherEnabledJobs =
    [
        "MalwareBlocker",
        "DownloadCleaner",
        "BlacklistSynchronizer",
        "Seeker",
        "CustomFormatScoreSyncer",
    ];

    private readonly TimeSpan _previousTriggerValue = StaticConfiguration.TriggerValue;
    private readonly ILogger<BackgroundJobManager> _logger = Substitute.For<ILogger<BackgroundJobManager>>();
    private IScheduler? _scheduler;
    private ServiceProvider? _provider;
    private DataContext? _dataContext;

    public Task InitializeAsync()
    {
        // Quartz keeps the logger of the last web host, which other tests have disposed.
        Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        StaticConfiguration.TriggerValue = _previousTriggerValue;
        if (_scheduler is not null)
        {
            try
            {
                await _scheduler.Shutdown(waitForJobsToComplete: false);
            }
            catch
            {
                // scheduler may never have started
            }
        }

        _provider?.Dispose();
        _dataContext?.Dispose();
    }

    private async Task<(BackgroundJobManager Manager, IScheduler Scheduler)> ArrangeAsync(
        string queueCleanerCron = "0 0/5 * * * ?",
        string malwareBlockerCron = "0 0/5 * * * ?",
        string downloadCleanerCron = "0 0/5 * * * ?",
        string blacklistSyncCron = "0 0/5 * * * ?",
        IScheduler? scheduler = null)
    {
        _dataContext = ConfigControllerTestDataFactory.CreateDataContext();
        _dataContext.SeekerConfigs.Add(new SeekerConfig
        {
            Id = Guid.NewGuid(),
            SearchEnabled = true,
            ProactiveSearchEnabled = true,
        });

        QueueCleanerConfig queueCleaner = await _dataContext.QueueCleanerConfigs.FirstAsync();
        queueCleaner.Enabled = true;
        queueCleaner.CronExpression = queueCleanerCron;

        ContentBlockerConfig malwareBlocker = await _dataContext.ContentBlockerConfigs.FirstAsync();
        malwareBlocker.Enabled = true;
        malwareBlocker.CronExpression = malwareBlockerCron;

        DownloadCleanerConfig downloadCleaner = await _dataContext.DownloadCleanerConfigs.FirstAsync();
        downloadCleaner.Enabled = true;
        downloadCleaner.CronExpression = downloadCleanerCron;

        BlacklistSyncConfig blacklistSync = await _dataContext.BlacklistSyncConfigs.FirstAsync();
        blacklistSync.Enabled = true;
        blacklistSync.CronExpression = blacklistSyncCron;

        ArrConfig sonarrConfig = await _dataContext.ArrConfigs.FirstAsync(config => config.Type == InstanceType.Sonarr);
        ArrInstance sonarrInstance = new()
        {
            Id = Guid.NewGuid(),
            ArrConfigId = sonarrConfig.Id,
            Enabled = true,
            Name = "Sonarr",
            Url = new Uri("http://localhost:8989"),
            ApiKey = "key",
        };
        _dataContext.ArrInstances.Add(sonarrInstance);
        _dataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            Id = Guid.NewGuid(),
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            UseCustomFormatScore = true,
        });

        await _dataContext.SaveChangesAsync();

        if (scheduler is null)
        {
            NameValueCollection properties = new()
            {
                ["quartz.scheduler.instanceName"] = $"Expired-{Guid.NewGuid():N}",
                ["quartz.threadPool.threadCount"] = "1",
                ["quartz.jobStore.type"] = "Quartz.Simpl.RAMJobStore, Quartz",
            };
            scheduler = await new StdSchedulerFactory(properties).GetScheduler();
        }

        _scheduler = scheduler;

        ISchedulerFactory schedulerFactory = Substitute.For<ISchedulerFactory>();
        schedulerFactory.GetScheduler(Arg.Any<CancellationToken>()).Returns(_scheduler);

        ServiceCollection services = new();
        services.AddSingleton(_dataContext);
        _provider = services.BuildServiceProvider();

        BackgroundJobManager manager = new(
            schedulerFactory,
            _provider.GetRequiredService<IServiceScopeFactory>(),
            _logger);
        return (manager, _scheduler);
    }

    private static async Task AssertTriggerCountAsync(IScheduler scheduler, string jobName, int expected)
    {
        (await scheduler.GetTriggersOfJob(new JobKey(jobName))).Count.ShouldBe(expected);
    }

    private List<object?[]> GetErrorLogs()
    {
        return _logger.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == "Log")
            .Select(call => call.GetArguments())
            .Where(args => args[0] is LogLevel level && level == LogLevel.Error)
            .ToList();
    }

    [Fact]
    public async Task StartAsync_ExpiredCron_LeavesLaterJobsScheduled()
    {
        (BackgroundJobManager manager, IScheduler scheduler) = await ArrangeAsync(
            queueCleanerCron: "0 0 * * * ? 2020");

        await manager.StartAsync(CancellationToken.None);

        (await scheduler.CheckExists(new JobKey("DownloadCleaner"))).ShouldBeTrue();
        await AssertTriggerCountAsync(scheduler, "DownloadCleaner", 1);
    }

    [Fact]
    public async Task StartAsync_SchedulesEveryJobWithItsConfiguredCron()
    {
        (BackgroundJobManager manager, IScheduler scheduler) = await ArrangeAsync(
            queueCleanerCron: "0 1 * * * ?",
            malwareBlockerCron: "0 2 * * * ?",
            downloadCleanerCron: "0 3 * * * ?",
            blacklistSyncCron: "0 4 * * * ?");

        await manager.StartAsync(CancellationToken.None);

        foreach ((string jobName, string cron) in new[]
        {
            ("QueueCleaner", "0 1 * * * ?"),
            ("MalwareBlocker", "0 2 * * * ?"),
            ("DownloadCleaner", "0 3 * * * ?"),
            ("BlacklistSynchronizer", "0 4 * * * ?"),
        })
        {
            ITrigger trigger = (await scheduler.GetTriggersOfJob(new JobKey(jobName))).ShouldHaveSingleItem();
            trigger.ShouldBeAssignableTo<ICronTrigger>()!.CronExpressionString.ShouldBe(cron);
        }
    }

    [Fact]
    public async Task StartAsync_ValidCron_SchedulesLaterJobs()
    {
        (BackgroundJobManager manager, IScheduler scheduler) = await ArrangeAsync();

        await manager.StartAsync(CancellationToken.None);

        (await scheduler.CheckExists(new JobKey("DownloadCleaner"))).ShouldBeTrue();
        await AssertTriggerCountAsync(scheduler, "DownloadCleaner", 1);
    }

    [Fact]
    public async Task StartAsync_ExpiredCron_LogsFailedJobWithItsName()
    {
        (BackgroundJobManager manager, _) = await ArrangeAsync(
            queueCleanerCron: "0 0 * * * ? 2020");

        await manager.StartAsync(CancellationToken.None);

        List<object?[]> errorLogs = GetErrorLogs();
        errorLogs.Any(args =>
            args[2]?.ToString() == "Failed to register job QueueCleaner"
            && args[3] is CustomValidationException validationException
            && validationException.Message
                == "Could not compute fire times for cron expression: 0 0 * * * ? 2020").ShouldBeTrue();
    }

    [Fact]
    public async Task StartAsync_ExpiredCron_LeavesFailedJobWithoutTrigger()
    {
        (BackgroundJobManager manager, IScheduler scheduler) = await ArrangeAsync(
            queueCleanerCron: "0 0 * * * ? 2020");

        await manager.StartAsync(CancellationToken.None);

        (await scheduler.CheckExists(new JobKey("QueueCleaner"))).ShouldBeTrue();
        await AssertTriggerCountAsync(scheduler, "QueueCleaner", 0);
    }

    [Fact]
    public async Task StartAsync_FirstJobFails_SchedulesEveryOtherEnabledJob()
    {
        (BackgroundJobManager manager, IScheduler scheduler) = await ArrangeAsync(
            queueCleanerCron: "0 0 * * * ? 2020");

        await manager.StartAsync(CancellationToken.None);

        foreach (string jobName in OtherEnabledJobs)
        {
            await AssertTriggerCountAsync(scheduler, jobName, 1);
        }
    }

    [Fact]
    public async Task StartAsync_MiddleJobFails_SchedulesJobsBeforeAndAfter()
    {
        (BackgroundJobManager manager, IScheduler scheduler) = await ArrangeAsync(
            downloadCleanerCron: "0 0 * * * ? 2020");

        await manager.StartAsync(CancellationToken.None);

        await AssertTriggerCountAsync(scheduler, "QueueCleaner", 1);
        await AssertTriggerCountAsync(scheduler, "MalwareBlocker", 1);
        await AssertTriggerCountAsync(scheduler, "DownloadCleaner", 0);
        await AssertTriggerCountAsync(scheduler, "BlacklistSynchronizer", 1);
        await AssertTriggerCountAsync(scheduler, "Seeker", 1);
        await AssertTriggerCountAsync(scheduler, "CustomFormatScoreSyncer", 1);
    }

    [Fact]
    public async Task StartAsync_Cancellation_IsNotSwallowed()
    {
        IScheduler scheduler = Substitute.For<IScheduler>();
        scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>()).Returns(false);
        scheduler.AddJob(Arg.Any<IJobDetail>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new OperationCanceledException()));
        (BackgroundJobManager manager, IScheduler arrangedScheduler) = await ArrangeAsync(scheduler: scheduler);

        await Should.ThrowAsync<OperationCanceledException>(() => manager.StartAsync(CancellationToken.None));

        await arrangedScheduler.Received(1).AddJob(
            Arg.Any<IJobDetail>(),
            Arg.Any<bool>(),
            Arg.Any<CancellationToken>());
        await arrangedScheduler.DidNotReceive().CheckExists(
            Arg.Is<JobKey>(key => key.Name == "DownloadCleaner"),
            Arg.Any<CancellationToken>());
        GetErrorLogs().ShouldBeEmpty();
    }

    [Fact]
    public async Task RegisterQueueCleanerJob_ExpiredCron_ThrowsReadableValidationException()
    {
        (BackgroundJobManager manager, _) = await ArrangeAsync();
        await manager.StartAsync(CancellationToken.None);

        CustomValidationException exception = await Should.ThrowAsync<CustomValidationException>(
            () => manager.RegisterQueueCleanerJob(new QueueCleanerConfig
            {
                Enabled = true,
                CronExpression = "0 0 * * * ? 2020",
            }));

        exception.Message.ShouldBe("Could not compute fire times for cron expression: 0 0 * * * ? 2020");
    }
}
