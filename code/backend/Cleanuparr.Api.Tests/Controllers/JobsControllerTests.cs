using System.Collections.Specialized;
using Cleanuparr.Api.Controllers;
using Cleanuparr.Api.Models;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Models;
using Cleanuparr.Infrastructure.Services;
using Cleanuparr.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Quartz;
using Quartz.Impl;
using Shouldly;
using Xunit;

namespace Cleanuparr.Api.Tests.Controllers;

public sealed class JobsControllerTests : IAsyncLifetime
{
    private const string InitialSchedule = "0 0/5 * * * ?";

    private readonly EventsContext _eventsContext = ConfigControllerTestDataFactory.CreateEventsContext();
    private readonly ServiceProvider _provider;
    private readonly ISchedulerFactory _schedulerFactory = Substitute.For<ISchedulerFactory>();
    private IScheduler _scheduler = null!;
    private JobsController _controller = null!;

    public JobsControllerTests()
    {
        ServiceCollection services = new();
        services.AddSingleton(_eventsContext);
        _provider = services.BuildServiceProvider();
    }

    public async Task InitializeAsync()
    {
        Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);

        NameValueCollection properties = new()
        {
            ["quartz.scheduler.instanceName"] = $"Jobs-{Guid.NewGuid():N}",
            ["quartz.threadPool.threadCount"] = "1",
            ["quartz.jobStore.type"] = "Quartz.Simpl.RAMJobStore, Quartz",
        };
        _scheduler = await new StdSchedulerFactory(properties).GetScheduler();
        _schedulerFactory.GetScheduler(Arg.Any<CancellationToken>()).Returns(_scheduler);

        JobKey jobKey = new(nameof(JobType.QueueCleaner));
        IJobDetail job = JobBuilder.Create<NoOpJob>()
            .WithIdentity(jobKey)
            .StoreDurably()
            .Build();
        await _scheduler.AddJob(job, replace: true);
        ITrigger trigger = TriggerBuilder.Create()
            .WithIdentity($"{jobKey.Name}-trigger")
            .ForJob(jobKey)
            .WithCronSchedule(InitialSchedule)
            .Build();
        await _scheduler.ScheduleJob(trigger);
        await _scheduler.Start();

        JobManagementService service = new(
            Substitute.For<ILogger<JobManagementService>>(),
            _schedulerFactory,
            _provider.GetRequiredService<IServiceScopeFactory>());
        _controller = new JobsController(service);
        ConfigControllerTestDataFactory.ConfigureProblemDetails(_controller);
    }

    public async Task DisposeAsync()
    {
        await _scheduler.Shutdown(waitForJobsToComplete: false);
        _provider.Dispose();
        _eventsContext.Dispose();
    }

    private static JobInfo JobFrom(IActionResult result) =>
        result.ShouldBeOfType<OkObjectResult>().Value.ShouldBeOfType<JobInfo>();

    [Fact]
    public async Task GetAllJobs_ReturnsTheScheduledJobs()
    {
        IActionResult result = await _controller.GetAllJobs();

        List<JobInfo> jobs = result.ShouldBeOfType<OkObjectResult>().Value
            .ShouldBeAssignableTo<IReadOnlyList<JobInfo>>()!.ToList();
        JobInfo job = jobs.ShouldHaveSingleItem();
        job.Name.ShouldBe("QueueCleaner");
        job.JobType.ShouldBe("QueueCleaner");
        job.Status.ShouldBe("Scheduled");
        job.Schedule.ShouldBe(InitialSchedule);
    }

    [Fact]
    public async Task GetJob_ReturnsTheJobDetails()
    {
        IActionResult result = await _controller.GetJob(JobType.QueueCleaner);

        JobInfo job = JobFrom(result);
        job.Name.ShouldBe("QueueCleaner");
        job.Status.ShouldBe("Scheduled");
        job.Schedule.ShouldBe(InitialSchedule);
        job.NextRunTime.ShouldNotBeNull();
    }

    [Fact]
    public async Task GetJob_UnknownJob_ReturnsNotFound()
    {
        IActionResult result = await _controller.GetJob(JobType.MalwareBlocker);

        ObjectResult problem = result.ShouldBeOfType<ObjectResult>();
        problem.StatusCode.ShouldBe(404);
        problem.Value.ShouldBeOfType<ProblemDetails>().Detail!.ShouldContain("MalwareBlocker");
    }

    [Fact]
    public async Task StartJob_SchedulesTheRequestedInterval()
    {
        ScheduleRequest request = new()
        {
            Schedule = new JobSchedule { Every = 10, Type = ScheduleUnit.Minutes },
        };

        IActionResult result = await _controller.StartJob(JobType.QueueCleaner, request);

        ResponseContract.Body(result).GetProperty("message").GetString()
            .ShouldBe("Job 'QueueCleaner' started successfully");
        JobInfo job = JobFrom(await _controller.GetJob(JobType.QueueCleaner));
        job.Schedule.ShouldBe("0 0/10 * ? * * *");
        (await _scheduler.GetTriggersOfJob(new JobKey(nameof(JobType.QueueCleaner)))).Count.ShouldBe(1);
    }

    [Fact]
    public async Task StartJob_WithInvalidSchedule_ReturnsBadRequestAndKeepsSchedule()
    {
        ScheduleRequest request = new()
        {
            Schedule = new JobSchedule { Every = 7, Type = ScheduleUnit.Minutes },
        };

        IActionResult result = await _controller.StartJob(JobType.QueueCleaner, request);

        ObjectResult problem = result.ShouldBeOfType<ObjectResult>();
        problem.StatusCode.ShouldBe(400);
        problem.Value.ShouldBeOfType<ProblemDetails>().Detail!.ShouldContain("Failed to start job");
        JobFrom(await _controller.GetJob(JobType.QueueCleaner)).Schedule.ShouldBe(InitialSchedule);
    }

    [Fact]
    public async Task UpdateJobSchedule_SetsTheNewSchedule()
    {
        ScheduleRequest request = new()
        {
            Schedule = new JobSchedule { Every = 15, Type = ScheduleUnit.Minutes },
        };

        IActionResult result = await _controller.UpdateJobSchedule(JobType.QueueCleaner, request);

        ResponseContract.Body(result).GetProperty("message").GetString()
            .ShouldBe("Job 'QueueCleaner' schedule updated successfully");
        JobInfo job = JobFrom(await _controller.GetJob(JobType.QueueCleaner));
        job.Schedule.ShouldBe("0 0/15 * ? * * *");
        (await _scheduler.GetTriggersOfJob(new JobKey(nameof(JobType.QueueCleaner)))).Count.ShouldBe(1);
    }

    [Fact]
    public async Task UpdateJobSchedule_WithInvalidSchedule_RefusesAndKeepsSchedule()
    {
        ScheduleRequest request = new()
        {
            Schedule = new JobSchedule { Every = 7, Type = ScheduleUnit.Minutes },
        };

        CustomValidationException exception = await Should.ThrowAsync<CustomValidationException>(
            () => _controller.UpdateJobSchedule(JobType.QueueCleaner, request));

        exception.Message.ShouldContain("Invalid value for Minutes: 7");
        JobFrom(await _controller.GetJob(JobType.QueueCleaner)).Schedule.ShouldBe(InitialSchedule);
    }

    private sealed class NoOpJob : IJob
    {
        public Task Execute(IJobExecutionContext context) => Task.CompletedTask;
    }
}
