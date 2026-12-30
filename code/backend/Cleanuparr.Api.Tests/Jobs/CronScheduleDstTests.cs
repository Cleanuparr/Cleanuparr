using System.Collections.Specialized;
using Cleanuparr.Api.Jobs;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Utilities;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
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

public sealed class CronScheduleDstTests : IDisposable
{
    private readonly string? _previousTimeZone;
    private readonly Func<DateTimeOffset> _previousUtcNow = SystemTime.UtcNow;
    private readonly Func<DateTimeOffset> _previousNow = SystemTime.Now;

    public CronScheduleDstTests()
    {
        // Quartz keeps the logger of the last web host, which other tests have disposed.
        Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
        _previousTimeZone = Environment.GetEnvironmentVariable("TZ");
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("TZ", _previousTimeZone);
        TimeZoneInfo.ClearCachedData();
        SystemTime.UtcNow = _previousUtcNow;
        SystemTime.Now = _previousNow;
        GC.SuppressFinalize(this);
    }

    private static void SetBerlinTime(DateTimeOffset utcNow)
    {
        Environment.SetEnvironmentVariable("TZ", "Europe/Berlin");
        TimeZoneInfo.ClearCachedData();
        SystemTime.UtcNow = () => utcNow;
        SystemTime.Now = () => TimeZoneInfo.ConvertTime(utcNow, TimeZoneInfo.Local);
    }

    private static void SetUtcTime(DateTimeOffset utcNow)
    {
        Environment.SetEnvironmentVariable("TZ", "UTC");
        TimeZoneInfo.ClearCachedData();
        SystemTime.UtcNow = () => utcNow;
        SystemTime.Now = () => utcNow;
    }

    [Fact]
    public void ValidateCronExpression_SixHourScheduleOnAutumnClockChange_IsAccepted()
    {
        // Saturday 24 October 2026, 23:00 CEST, the evening before the clocks fall back.
        SetBerlinTime(new DateTimeOffset(2026, 10, 24, 21, 0, 0, TimeSpan.Zero));
        TimeZoneInfo.Local.Id.ShouldBe("Europe/Berlin");

        Should.NotThrow(() => CronValidationHelper.ValidateCronExpression("0 0 0/6 * * ?"));
    }

    [Fact]
    public async Task BackgroundJobManagerStart_SixHourScheduleOnAutumnClockChange_SchedulesTriggers()
    {
        SetBerlinTime(new DateTimeOffset(2026, 10, 24, 21, 0, 0, TimeSpan.Zero));
        TimeZoneInfo.Local.Id.ShouldBe("Europe/Berlin");

        await StartBackgroundJobManagerAndAssertTriggersAsync("0 0 0/6 * * ?", TimeSpan.FromHours(7));
    }

    [Fact]
    public async Task BackgroundJobManagerStart_OffsetSixHourScheduleOnSpringClockChange_SchedulesTriggers()
    {
        // Saturday 28 March 2026, 19:00 CET, the evening before the clocks spring forward.
        SetBerlinTime(new DateTimeOffset(2026, 3, 28, 18, 0, 0, TimeSpan.Zero));
        TimeZoneInfo.Local.Id.ShouldBe("Europe/Berlin");

        await StartBackgroundJobManagerAndAssertTriggersAsync("0 0 2/6 * * ?", TimeSpan.FromHours(6));
    }

    private static async Task StartBackgroundJobManagerAndAssertTriggersAsync(
        string queueCleanerCron,
        TimeSpan expectedTriggerValue)
    {
        TimeSpan previousTriggerValue = StaticConfiguration.TriggerValue;
        DataContext dataContext = ConfigControllerTestDataFactory.CreateDataContext();
        ServiceProvider? provider = null;
        IScheduler? scheduler = null;
        try
        {
            StaticConfiguration.TriggerValue = TimeSpan.Zero;
            dataContext.SeekerConfigs.Add(new SeekerConfig
            {
                Id = Guid.NewGuid(),
                SearchEnabled = false,
                ProactiveSearchEnabled = false,
            });
            QueueCleanerConfig queueCleaner = await dataContext.QueueCleanerConfigs.FirstAsync();
            queueCleaner.Enabled = true;
            queueCleaner.CronExpression = queueCleanerCron;
            DownloadCleanerConfig downloadCleaner = await dataContext.DownloadCleanerConfigs.FirstAsync();
            downloadCleaner.Enabled = true;
            downloadCleaner.CronExpression = "0 0/5 * * * ?";
            await dataContext.SaveChangesAsync();

            NameValueCollection properties = new()
            {
                ["quartz.scheduler.instanceName"] = $"Dst-{Guid.NewGuid():N}",
                ["quartz.threadPool.threadCount"] = "1",
                ["quartz.jobStore.type"] = "Quartz.Simpl.RAMJobStore, Quartz",
            };
            scheduler = await new StdSchedulerFactory(properties).GetScheduler();

            ISchedulerFactory schedulerFactory = Substitute.For<ISchedulerFactory>();
            schedulerFactory.GetScheduler(Arg.Any<CancellationToken>()).Returns(scheduler);

            ServiceCollection services = new();
            services.AddSingleton(dataContext);
            provider = services.BuildServiceProvider();

            BackgroundJobManager manager = new(
                schedulerFactory,
                provider.GetRequiredService<IServiceScopeFactory>(),
                Substitute.For<ILogger<BackgroundJobManager>>());

            await manager.StartAsync(CancellationToken.None);

            (await scheduler.GetTriggersOfJob(new JobKey("QueueCleaner"))).Count.ShouldBe(1);
            (await scheduler.GetTriggersOfJob(new JobKey("DownloadCleaner"))).Count.ShouldBe(1);
            StaticConfiguration.TriggerValue.ShouldBe(expectedTriggerValue);
        }
        finally
        {
            StaticConfiguration.TriggerValue = previousTriggerValue;
            if (scheduler is not null)
            {
                try
                {
                    await scheduler.Shutdown(waitForJobsToComplete: false);
                }
                catch
                {
                    // scheduler may never have started
                }
            }

            provider?.Dispose();
            dataContext.Dispose();
        }
    }

    [Fact]
    public void ValidateCronExpression_SixHourScheduleOnSpringClockChange_IsAccepted()
    {
        // Saturday 28 March 2026, 23:00 CET, the evening before the clocks spring forward.
        SetBerlinTime(new DateTimeOffset(2026, 3, 28, 22, 0, 0, TimeSpan.Zero));
        TimeZoneInfo.Local.Id.ShouldBe("Europe/Berlin");

        Should.NotThrow(() => CronValidationHelper.ValidateCronExpression("0 0 0/6 * * ?"));
    }

    [Fact]
    public void ValidateCronExpression_OffsetSixHourScheduleOnSpringClockChange_IsAccepted()
    {
        // Saturday 28 March 2026, 19:00 CET, the evening before the clocks spring forward.
        SetBerlinTime(new DateTimeOffset(2026, 3, 28, 18, 0, 0, TimeSpan.Zero));
        TimeZoneInfo.Local.Id.ShouldBe("Europe/Berlin");

        (TimeSpan elapsed, TimeSpan localClock) = CronValidationHelper.GetTriggerIntervals("0 0 2/6 * * ?");
        elapsed.ShouldBe(TimeSpan.FromHours(6));
        localClock.ShouldBe(TimeSpan.FromHours(7));

        Should.NotThrow(() => CronValidationHelper.ValidateCronExpression("0 0 2/6 * * ?"));
    }

    [Fact]
    public void ValidateCronExpression_HalfHourOffsetSixHourScheduleOnSpringClockChange_IsAccepted()
    {
        // Saturday 28 March 2026, 19:00 CET, the evening before the clocks spring forward.
        SetBerlinTime(new DateTimeOffset(2026, 3, 28, 18, 0, 0, TimeSpan.Zero));
        TimeZoneInfo.Local.Id.ShouldBe("Europe/Berlin");

        (TimeSpan elapsed, TimeSpan localClock) = CronValidationHelper.GetTriggerIntervals("0 30 2/6 * * ?");
        elapsed.ShouldBe(TimeSpan.FromHours(6));
        localClock.ShouldBe(TimeSpan.FromHours(7));

        Should.NotThrow(() => CronValidationHelper.ValidateCronExpression("0 30 2/6 * * ?"));
    }

    [Fact]
    public void Control_ValidateCronExpression_OffsetSixHourScheduleOnAutumnClockChange_IsAccepted()
    {
        // Saturday 24 October 2026, 23:00 CEST, the evening before the clocks fall back.
        SetBerlinTime(new DateTimeOffset(2026, 10, 24, 21, 0, 0, TimeSpan.Zero));
        TimeZoneInfo.Local.Id.ShouldBe("Europe/Berlin");

        Should.NotThrow(() => CronValidationHelper.ValidateCronExpression("0 0 2/6 * * ?"));
    }

    [Fact]
    public void Control_ValidateCronExpression_SevenHourScheduleOnSpringClockChange_IsRefused()
    {
        // Saturday 28 March 2026, 19:00 CET, the evening before the clocks spring forward.
        SetBerlinTime(new DateTimeOffset(2026, 3, 28, 18, 0, 0, TimeSpan.Zero));
        TimeZoneInfo.Local.Id.ShouldBe("Europe/Berlin");

        CustomValidationException exception = Should.Throw<CustomValidationException>(
            () => CronValidationHelper.ValidateCronExpression("0 0 6/7 * * ?"));
        exception.Message.ShouldContain("maximum 6 hours");
    }

    [Fact]
    public void Control_ValidateCronExpression_EightHourScheduleOnOrdinaryDay_IsRefused()
    {
        SetBerlinTime(new DateTimeOffset(2026, 10, 20, 10, 0, 0, TimeSpan.Zero));
        TimeZoneInfo.Local.Id.ShouldBe("Europe/Berlin");

        CustomValidationException exception = Should.Throw<CustomValidationException>(
            () => CronValidationHelper.ValidateCronExpression("0 0 0/8 * * ?"));
        exception.Message.ShouldContain("maximum 6 hours");
    }

    [Fact]
    public void Control_ValidateCronExpression_EightHourScheduleOnSpringClockChange_IsRefused()
    {
        // Saturday 28 March 2026, 19:00 CET, the evening before the clocks spring forward.
        SetBerlinTime(new DateTimeOffset(2026, 3, 28, 18, 0, 0, TimeSpan.Zero));
        TimeZoneInfo.Local.Id.ShouldBe("Europe/Berlin");

        CustomValidationException exception = Should.Throw<CustomValidationException>(
            () => CronValidationHelper.ValidateCronExpression("0 0 0/8 * * ?"));
        exception.Message.ShouldContain("maximum 6 hours");
    }

    [Fact]
    public void Control_ValidateCronExpression_EightHourScheduleOnAutumnClockChange_IsRefused()
    {
        // Saturday 24 October 2026, 23:00 CEST, the evening before the clocks fall back.
        SetBerlinTime(new DateTimeOffset(2026, 10, 24, 21, 0, 0, TimeSpan.Zero));
        TimeZoneInfo.Local.Id.ShouldBe("Europe/Berlin");

        CustomValidationException exception = Should.Throw<CustomValidationException>(
            () => CronValidationHelper.ValidateCronExpression("0 0 0/8 * * ?"));
        exception.Message.ShouldContain("maximum 6 hours");
    }

    [Fact]
    public void ValidateCronExpression_SixHourScheduleWithoutClockChange_IsAccepted()
    {
        DateTimeOffset start = new(2026, 10, 24, 21, 0, 0, TimeSpan.Zero);
        SetUtcTime(start);
        TimeZoneInfo.Local.Id.ShouldBe("UTC");

        Should.NotThrow(() => CronValidationHelper.ValidateCronExpression("0 0 0/6 * * ?"));
    }

    [Fact]
    public void ValidateCronExpression_SevenHourScheduleOnOrdinaryDay_IsRefused()
    {
        DateTimeOffset start = new(2026, 10, 20, 10, 0, 0, TimeSpan.Zero);
        SetBerlinTime(start);
        TimeZoneInfo.Local.Id.ShouldBe("Europe/Berlin");

        CustomValidationException exception = Should.Throw<CustomValidationException>(
            () => CronValidationHelper.ValidateCronExpression("0 0 0/7 * * ?"));
        exception.Message.ShouldContain("maximum 6 hours");
    }

    [Fact]
    public void ValidateCronExpression_SevenHourScheduleOnAutumnClockChange_IsRefused()
    {
        // Saturday 24 October 2026, 23:00 CEST, the evening before the clocks fall back.
        SetBerlinTime(new DateTimeOffset(2026, 10, 24, 21, 0, 0, TimeSpan.Zero));
        TimeZoneInfo.Local.Id.ShouldBe("Europe/Berlin");

        CustomValidationException exception = Should.Throw<CustomValidationException>(
            () => CronValidationHelper.ValidateCronExpression("0 0 0/7 * * ?"));
        exception.Message.ShouldContain("maximum 6 hours");
    }
}
