using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Models;
using Cleanuparr.Infrastructure.Services;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Quartz;
using Quartz.Impl.Matchers;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Services;

public class JobManagementServiceTests : IDisposable
{
    private readonly ILogger<JobManagementService> _logger;
    private readonly ISchedulerFactory _schedulerFactory;
    private readonly IScheduler _scheduler;
    private readonly EventsContext _eventsContext;
    private readonly ServiceProvider _serviceProvider;
    private readonly JobManagementService _service;

    public JobManagementServiceTests()
    {
        _logger = Substitute.For<ILogger<JobManagementService>>();
        _schedulerFactory = Substitute.For<ISchedulerFactory>();
        _scheduler = Substitute.For<IScheduler>();

        _schedulerFactory.GetScheduler(Arg.Any<CancellationToken>())
            .Returns(_scheduler);

        _eventsContext = TestEventsContextFactory.Create();
        _serviceProvider = new ServiceCollection()
            .AddSingleton(_eventsContext)
            .BuildServiceProvider();

        _service = new JobManagementService(
            _logger,
            _schedulerFactory,
            _serviceProvider.GetRequiredService<IServiceScopeFactory>());
    }

    public void Dispose()
    {
        _serviceProvider.Dispose();
        _eventsContext.Dispose();
        GC.SuppressFinalize(this);
    }

    private static JobRun Run(JobType type, JobRunStatus? status, DateTimeOffset startedAt, string? error = null) => new()
    {
        Id = Guid.NewGuid(),
        Type = type,
        Status = status,
        StartedAt = startedAt,
        ErrorMessage = error,
    };

    private void SetUpScheduledJob(JobType jobType)
    {
        JobKey jobKey = new(jobType.ToString());
        ITrigger trigger = Substitute.For<ITrigger>();
        trigger.Key.Returns(new TriggerKey("test-trigger"));

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>()).Returns(true);
        _scheduler.GetJobGroupNames(Arg.Any<CancellationToken>()).Returns(new List<string> { "DEFAULT" });
        _scheduler.GetJobKeys(Arg.Any<GroupMatcher<JobKey>>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<JobKey> { jobKey });
        _scheduler.GetTriggersOfJob(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(new List<ITrigger> { trigger });
        _scheduler.GetTriggerState(Arg.Any<TriggerKey>(), Arg.Any<CancellationToken>())
            .Returns(TriggerState.Normal);
    }

    #region StartJob Tests

    [Fact]
    public async Task StartJob_WithInvalidDirectCronExpression_ReturnsFalse()
    {
        // Arrange
        var jobType = JobType.QueueCleaner;
        var invalidCron = "invalid-cron";

        // Act
        var result = await _service.StartJob(jobType, directCronExpression: invalidCron);

        // Assert
        result.ShouldBeFalse();
    }

    [Fact]
    public async Task StartJob_JobDoesNotExist_ReturnsFalse()
    {
        // Arrange
        var jobType = JobType.QueueCleaner;
        var cronExpression = "0 0/5 * * * ?"; // Every 5 minutes

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(false);

        // Act
        var result = await _service.StartJob(jobType, directCronExpression: cronExpression);

        // Assert
        result.ShouldBeFalse();
        _logger.HasLogContaining(LogLevel.Error, "does not exist").ShouldBeTrue();
    }

    [Fact]
    public async Task StartJob_WithValidCronExpression_ReturnsTrue()
    {
        // Arrange
        var jobType = JobType.QueueCleaner;
        var cronExpression = "0 0/5 * * * ?"; // Every 5 minutes

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(true);
        _scheduler.GetTriggersOfJob(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(new List<ITrigger>());
        _scheduler.ScheduleJob(Arg.Any<ITrigger>(), Arg.Any<CancellationToken>())
            .Returns(DateTimeOffset.Now);

        // Act
        var result = await _service.StartJob(jobType, directCronExpression: cronExpression);

        // Assert
        result.ShouldBeTrue();
        await _scheduler.Received(1).ScheduleJob(Arg.Any<ITrigger>(), Arg.Any<CancellationToken>());
        await _scheduler.Received(1).ResumeJob(Arg.Any<JobKey>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartJob_WithSchedule_ReturnsTrue()
    {
        // Arrange
        var jobType = JobType.MalwareBlocker;
        var schedule = new JobSchedule { Every = 5, Type = ScheduleUnit.Minutes };

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(true);
        _scheduler.GetTriggersOfJob(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(new List<ITrigger>());
        _scheduler.ScheduleJob(Arg.Any<ITrigger>(), Arg.Any<CancellationToken>())
            .Returns(DateTimeOffset.Now);

        // Act
        var result = await _service.StartJob(jobType, schedule: schedule);

        // Assert
        result.ShouldBeTrue();
        await _scheduler.Received(1).ScheduleJob(Arg.Any<ITrigger>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartJob_WithNoScheduleOrCron_CreatesOneTimeTrigger()
    {
        // Arrange
        var jobType = JobType.DownloadCleaner;

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(true);
        _scheduler.GetTriggersOfJob(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(new List<ITrigger>());
        _scheduler.ScheduleJob(Arg.Any<ITrigger>(), Arg.Any<CancellationToken>())
            .Returns(DateTimeOffset.Now);

        // Act
        var result = await _service.StartJob(jobType);

        // Assert
        result.ShouldBeTrue();
        await _scheduler.Received(1).ScheduleJob(
            Arg.Is<ITrigger>(t => t.Key.Name.Contains("onetime")),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartJob_CleansUpExistingTriggers_BeforeSchedulingNew()
    {
        // Arrange
        var jobType = JobType.QueueCleaner;
        var cronExpression = "0 0/5 * * * ?";

        var existingTrigger = Substitute.For<ITrigger>();
        existingTrigger.Key.Returns(new TriggerKey("existing-trigger"));

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(true);
        _scheduler.GetTriggersOfJob(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(new List<ITrigger> { existingTrigger });
        _scheduler.ScheduleJob(Arg.Any<ITrigger>(), Arg.Any<CancellationToken>())
            .Returns(DateTimeOffset.Now);

        // Act
        var result = await _service.StartJob(jobType, directCronExpression: cronExpression);

        // Assert
        result.ShouldBeTrue();
        await _scheduler.Received(1).UnscheduleJob(
            Arg.Is<TriggerKey>(k => k.Name == "existing-trigger"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartJob_WhenSchedulerThrows_ReturnsFalse()
    {
        // Arrange
        var jobType = JobType.QueueCleaner;
        var cronExpression = "0 0/5 * * * ?";

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new Exception("Scheduler error"));

        // Act
        var result = await _service.StartJob(jobType, directCronExpression: cronExpression);

        // Assert
        result.ShouldBeFalse();
    }

    #endregion

    #region StopJob Tests

    [Fact]
    public async Task StopJob_JobDoesNotExist_ReturnsFalse()
    {
        // Arrange
        var jobType = JobType.QueueCleaner;

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(false);

        // Act
        var result = await _service.StopJob(jobType);

        // Assert
        result.ShouldBeFalse();
    }

    [Fact]
    public async Task StopJob_JobExists_CleansUpTriggersAndReturnsTrue()
    {
        // Arrange
        var jobType = JobType.MalwareBlocker;

        var trigger = Substitute.For<ITrigger>();
        trigger.Key.Returns(new TriggerKey("test-trigger"));

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(true);
        _scheduler.GetTriggersOfJob(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(new List<ITrigger> { trigger });

        // Act
        var result = await _service.StopJob(jobType);

        // Assert
        result.ShouldBeTrue();
        await _scheduler.Received(1).UnscheduleJob(Arg.Any<TriggerKey>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StopJob_WhenSchedulerThrows_ReturnsFalse()
    {
        // Arrange
        var jobType = JobType.QueueCleaner;

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new Exception("Scheduler error"));

        // Act
        var result = await _service.StopJob(jobType);

        // Assert
        result.ShouldBeFalse();
    }

    #endregion

    #region GetJob Tests

    [Fact]
    public async Task GetJob_JobDoesNotExist_ReturnsNotFoundStatus()
    {
        // Arrange
        var jobType = JobType.QueueCleaner;

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(false);

        // Act
        var result = await _service.GetJob(jobType);

        // Assert
        result.Status.ShouldBe("Not Found");
        result.Name.ShouldBe("QueueCleaner");
    }

    [Fact]
    public async Task GetJob_JobExistsNoTriggers_ReturnsNotScheduledStatus()
    {
        // Arrange
        var jobType = JobType.QueueCleaner;

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(true);
        _scheduler.GetTriggersOfJob(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(new List<ITrigger>());

        // Act
        var result = await _service.GetJob(jobType);

        // Assert
        result.Status.ShouldBe("Not Scheduled");
    }

    [Theory]
    [InlineData(TriggerState.Normal, "Scheduled")]
    [InlineData(TriggerState.Paused, "Paused")]
    [InlineData(TriggerState.Complete, "Complete")]
    [InlineData(TriggerState.Error, "Error")]
    [InlineData(TriggerState.Blocked, "Running")]
    [InlineData(TriggerState.None, "Not Scheduled")]
    public async Task GetJob_WithTrigger_ReturnsCorrectStatus(TriggerState triggerState, string expectedStatus)
    {
        // Arrange
        var jobType = JobType.QueueCleaner;

        var trigger = Substitute.For<ITrigger>();
        trigger.Key.Returns(new TriggerKey("test-trigger"));
        trigger.GetNextFireTimeUtc().Returns(DateTimeOffset.UtcNow.AddMinutes(5));
        trigger.GetPreviousFireTimeUtc().Returns(DateTimeOffset.UtcNow.AddMinutes(-5));

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(true);
        _scheduler.GetTriggersOfJob(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(new List<ITrigger> { trigger });
        _scheduler.GetTriggerState(Arg.Any<TriggerKey>(), Arg.Any<CancellationToken>())
            .Returns(triggerState);

        // Act
        var result = await _service.GetJob(jobType);

        // Assert
        result.Status.ShouldBe(expectedStatus);
    }

    [Fact]
    public async Task GetJob_WhenSchedulerThrows_ReturnsErrorStatus()
    {
        // Arrange
        var jobType = JobType.QueueCleaner;

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new Exception("Scheduler error"));

        // Act
        var result = await _service.GetJob(jobType);

        // Assert
        result.Status.ShouldBe("Error");
    }

    #endregion

    #region GetAllJobs Tests

    [Fact]
    public async Task GetAllJobs_NoJobs_ReturnsEmptyList()
    {
        // Arrange
        _scheduler.GetJobGroupNames(Arg.Any<CancellationToken>())
            .Returns(new List<string>());

        // Act
        var result = await _service.GetAllJobs();

        // Assert
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task GetAllJobs_WithJobs_ReturnsJobList()
    {
        // Arrange
        var jobKey = new JobKey("QueueCleaner");
        var trigger = Substitute.For<ITrigger>();
        trigger.Key.Returns(new TriggerKey("test-trigger"));
        trigger.GetNextFireTimeUtc().Returns(DateTimeOffset.UtcNow.AddMinutes(5));

        _scheduler.GetJobGroupNames(Arg.Any<CancellationToken>())
            .Returns(new List<string> { "DEFAULT" });
        _scheduler.GetJobKeys(Arg.Any<GroupMatcher<JobKey>>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<JobKey> { jobKey });
        _scheduler.GetTriggersOfJob(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(new List<ITrigger> { trigger });
        _scheduler.GetTriggerState(Arg.Any<TriggerKey>(), Arg.Any<CancellationToken>())
            .Returns(TriggerState.Normal);

        // Act
        var result = await _service.GetAllJobs();

        // Assert
        result.ShouldHaveSingleItem();
        result[0].Name.ShouldBe("QueueCleaner");
        result[0].Status.ShouldBe("Scheduled");
    }

    [Fact]
    public async Task GetAllJobs_WhenSchedulerThrows_ReturnsEmptyList()
    {
        // Arrange
        _scheduler.GetJobGroupNames(Arg.Any<CancellationToken>())
            .ThrowsAsync(new Exception("Scheduler error"));

        // Act
        var result = await _service.GetAllJobs();

        // Assert
        result.ShouldBeEmpty();
    }

    #endregion

    #region TriggerJobOnce Tests

    [Fact]
    public async Task TriggerJobOnce_JobDoesNotExist_ReturnsFalse()
    {
        // Arrange
        var jobType = JobType.QueueCleaner;

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(false);

        // Act
        var result = await _service.TriggerJobOnce(jobType);

        // Assert
        result.ShouldBeFalse();
    }

    [Fact]
    public async Task TriggerJobOnce_JobExists_TriggersJobAndReturnsTrue()
    {
        // Arrange
        var jobType = JobType.MalwareBlocker;

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(true);
        _scheduler.ScheduleJob(Arg.Any<ITrigger>(), Arg.Any<CancellationToken>())
            .Returns(DateTimeOffset.Now);

        // Act
        var result = await _service.TriggerJobOnce(jobType);

        // Assert
        result.ShouldBeTrue();
        await _scheduler.Received(1).ScheduleJob(
            Arg.Is<ITrigger>(t => t.Key.Name.Contains("immediate") && t.Key.Name.Contains("manual")),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TriggerJobOnce_GivesEveryOneTimeTriggerADistinctIdentity()
    {
        // Arrange
        List<ITrigger> scheduled = [];
        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(true);
        _scheduler.ScheduleJob(Arg.Do<ITrigger>(scheduled.Add), Arg.Any<CancellationToken>())
            .Returns(DateTimeOffset.Now);

        // Act
        await _service.TriggerJobOnce(JobType.MalwareBlocker);
        await _service.TriggerJobOnce(JobType.MalwareBlocker);

        // Assert
        scheduled.Count.ShouldBe(2);
        scheduled[0].Key.Name.ShouldStartWith("MalwareBlocker-immediate-manual-");
        scheduled[1].Key.Name.ShouldNotBe(scheduled[0].Key.Name);
    }

    [Fact]
    public async Task TriggerJobOnce_ManualRun_MarksTheTriggerAsManual()
    {
        List<ITrigger> scheduled = [];
        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(true);
        _scheduler.ScheduleJob(Arg.Do<ITrigger>(scheduled.Add), Arg.Any<CancellationToken>())
            .Returns(DateTimeOffset.Now);

        await _service.TriggerJobOnce(JobType.BlacklistSynchronizer, isManualRun: true);

        ITrigger trigger = scheduled.ShouldHaveSingleItem();
        trigger.JobDataMap.GetBoolean(ContextProvider.ManualRunKey).ShouldBeTrue();
    }

    [Fact]
    public async Task TriggerJobOnce_ConfigTrigger_IsNotMarkedAsManual()
    {
        List<ITrigger> scheduled = [];
        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(true);
        _scheduler.ScheduleJob(Arg.Do<ITrigger>(scheduled.Add), Arg.Any<CancellationToken>())
            .Returns(DateTimeOffset.Now);

        await _service.TriggerJobOnce(JobType.BlacklistSynchronizer);

        ITrigger trigger = scheduled.ShouldHaveSingleItem();
        trigger.JobDataMap.ContainsKey(ContextProvider.ManualRunKey).ShouldBeFalse();
    }

    [Fact]
    public async Task TriggerJobOnce_WhenSchedulerThrows_ReturnsFalse()
    {
        // Arrange
        var jobType = JobType.QueueCleaner;

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new Exception("Scheduler error"));

        // Act
        var result = await _service.TriggerJobOnce(jobType);

        // Assert
        result.ShouldBeFalse();
    }

    #endregion

    #region UpdateJobSchedule Tests

    [Fact]
    public async Task UpdateJobSchedule_NullSchedule_ThrowsArgumentNullException()
    {
        // Arrange
        var jobType = JobType.QueueCleaner;

        // Act & Assert
        await Should.ThrowAsync<ArgumentNullException>(() => _service.UpdateJobSchedule(jobType, null!));
    }

    [Fact]
    public async Task UpdateJobSchedule_JobDoesNotExist_ReturnsFalse()
    {
        // Arrange
        var jobType = JobType.QueueCleaner;
        var schedule = new JobSchedule { Every = 5, Type = ScheduleUnit.Minutes };

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(false);

        // Act
        var result = await _service.UpdateJobSchedule(jobType, schedule);

        // Assert
        result.ShouldBeFalse();
    }

    [Fact]
    public async Task UpdateJobSchedule_ValidSchedule_ReturnsTrue()
    {
        // Arrange
        var jobType = JobType.DownloadCleaner;
        var schedule = new JobSchedule { Every = 10, Type = ScheduleUnit.Minutes };

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(true);
        _scheduler.GetTriggersOfJob(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(new List<ITrigger>());
        _scheduler.ScheduleJob(Arg.Any<ITrigger>(), Arg.Any<CancellationToken>())
            .Returns(DateTimeOffset.Now);

        // Act
        var result = await _service.UpdateJobSchedule(jobType, schedule);

        // Assert
        result.ShouldBeTrue();
        await _scheduler.Received(1).ScheduleJob(Arg.Any<ITrigger>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpdateJobSchedule_WhenSchedulerThrows_ReturnsFalse()
    {
        // Arrange
        var jobType = JobType.QueueCleaner;
        var schedule = new JobSchedule { Every = 5, Type = ScheduleUnit.Minutes };

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new Exception("Scheduler error"));

        // Act
        var result = await _service.UpdateJobSchedule(jobType, schedule);

        // Assert
        result.ShouldBeFalse();
    }

    #endregion

    #region GetMainTrigger Tests

    [Fact]
    public async Task GetMainTrigger_JobDoesNotExist_ReturnsNull()
    {
        // Arrange
        var jobType = JobType.QueueCleaner;

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(false);

        // Act
        var result = await _service.GetMainTrigger(jobType);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task GetMainTrigger_TriggerExists_ReturnsTrigger()
    {
        // Arrange
        var jobType = JobType.MalwareBlocker;
        var expectedTriggerKey = new TriggerKey("MalwareBlocker-trigger");

        var trigger = Substitute.For<ITrigger>();
        trigger.Key.Returns(expectedTriggerKey);

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .Returns(true);
        _scheduler.GetTrigger(expectedTriggerKey, Arg.Any<CancellationToken>())
            .Returns(trigger);

        // Act
        var result = await _service.GetMainTrigger(jobType);

        // Assert
        result.ShouldNotBeNull();
        result.Key.ShouldBe(expectedTriggerKey);
    }

    [Fact]
    public async Task GetMainTrigger_WhenSchedulerThrows_ReturnsNull()
    {
        // Arrange
        var jobType = JobType.QueueCleaner;

        _scheduler.CheckExists(Arg.Any<JobKey>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new Exception("Scheduler error"));

        // Act
        var result = await _service.GetMainTrigger(jobType);

        // Assert
        result.ShouldBeNull();
    }

    #endregion

    #region Last Run Tests

    [Fact]
    public async Task GetJob_WhenLatestFinishedRunFailed_ReturnsStatusAndError()
    {
        SetUpScheduledJob(JobType.QueueCleaner);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        _eventsContext.JobRuns.Add(Run(JobType.QueueCleaner, JobRunStatus.Completed, now.AddHours(-2)));
        _eventsContext.JobRuns.Add(Run(JobType.QueueCleaner, JobRunStatus.Failed, now.AddHours(-1), "boom"));
        _eventsContext.JobRuns.Add(Run(JobType.QueueCleaner, null, now));
        await _eventsContext.SaveChangesAsync();

        JobInfo result = await _service.GetJob(JobType.QueueCleaner);

        result.LastRunStatus.ShouldBe(JobRunStatus.Failed);
        result.LastRunError.ShouldBe("boom");
    }

    [Fact]
    public async Task GetJob_WhenJobNeverRan_LeavesLastRunEmpty()
    {
        SetUpScheduledJob(JobType.QueueCleaner);

        JobInfo result = await _service.GetJob(JobType.QueueCleaner);

        result.LastRunStatus.ShouldBeNull();
        result.LastRunError.ShouldBeNull();
    }

    [Fact]
    public async Task GetAllJobs_FillsLastRunFromTheLatestRunOfEachType()
    {
        SetUpScheduledJob(JobType.QueueCleaner);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        _eventsContext.JobRuns.Add(Run(JobType.QueueCleaner, JobRunStatus.Failed, now.AddHours(-2), "old"));
        _eventsContext.JobRuns.Add(Run(JobType.QueueCleaner, JobRunStatus.Completed, now.AddHours(-1)));
        _eventsContext.JobRuns.Add(Run(JobType.QueueCleaner, null, now));
        _eventsContext.JobRuns.Add(Run(JobType.MalwareBlocker, JobRunStatus.Failed, now, "other"));
        await _eventsContext.SaveChangesAsync();

        IReadOnlyList<JobInfo> result = await _service.GetAllJobs();

        result.ShouldHaveSingleItem();
        result[0].LastRunStatus.ShouldBe(JobRunStatus.Completed);
        result[0].LastRunError.ShouldBeNull();
    }

    [Fact]
    public async Task GetAllJobs_WhenTheRunHistoryIsUnavailable_StillReturnsTheJobs()
    {
        SetUpScheduledJob(JobType.QueueCleaner);
        using ServiceProvider providerWithoutEvents = new ServiceCollection().BuildServiceProvider();
        JobManagementService service = new(
            _logger,
            _schedulerFactory,
            providerWithoutEvents.GetRequiredService<IServiceScopeFactory>());

        IReadOnlyList<JobInfo> result = await service.GetAllJobs();

        result.ShouldHaveSingleItem().LastRunStatus.ShouldBeNull();
        _logger.HasLogContaining(LogLevel.Error, "Error getting last job runs").ShouldBeTrue();
    }

    #endregion
}
