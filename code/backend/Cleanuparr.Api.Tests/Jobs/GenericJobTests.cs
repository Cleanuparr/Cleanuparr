using Cleanuparr.Api.Hubs;
using Cleanuparr.Api.Jobs;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DryRun;
using Cleanuparr.Infrastructure.Features.Jobs;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Infrastructure.Models;
using Cleanuparr.Infrastructure.Services.Interfaces;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration.General;
using Cleanuparr.Persistence.Models.State;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Quartz;
using Shouldly;
using Xunit;

namespace Cleanuparr.Api.Tests.Jobs;

public sealed class GenericJobTests : IDisposable
{
    private readonly EventsContext _eventsContext;
    private readonly DataContext _dataContext;
    private readonly DryRunActivity _dryRunActivity;
    private readonly ServiceProvider _serviceProvider;
    private readonly Seeker _handler = new();
    private readonly IClientProxy _clientProxy = Substitute.For<IClientProxy>();
    private readonly ILogger<GenericJob<Seeker>> _logger = Substitute.For<ILogger<GenericJob<Seeker>>>();

    public GenericJobTests()
    {
        _eventsContext = ConfigControllerTestDataFactory.CreateEventsContext();
        _dataContext = ConfigControllerTestDataFactory.CreateDataContext();
        _dryRunActivity = new DryRunActivity();

        IJobManagementService jobManagementService = Substitute.For<IJobManagementService>();
        jobManagementService.GetJob(Arg.Any<JobType>()).Returns(new JobInfo { JobType = nameof(JobType.Seeker) });

        IHubClients hubClients = Substitute.For<IHubClients>();
        hubClients.All.Returns(_clientProxy);
        IHubContext<AppHub> hubContext = Substitute.For<IHubContext<AppHub>>();
        hubContext.Clients.Returns(hubClients);

        ServiceCollection services = new();
        services.AddSingleton(_eventsContext);
        services.AddSingleton(hubContext);
        services.AddSingleton(jobManagementService);
        services.AddSingleton(_handler);
        services.AddScoped<IDryRunInterceptor>(_ =>
            new DryRunInterceptor(Substitute.For<ILogger<DryRunInterceptor>>(), _dataContext));
        _serviceProvider = services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _serviceProvider.Dispose();
        _eventsContext.Dispose();
        _dataContext.Dispose();
    }

    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private GenericJob<Seeker> BuildJob() => new(
        _logger,
        _serviceProvider.GetRequiredService<IServiceScopeFactory>(),
        new FakeTimeProvider(Now),
        _dryRunActivity);

    [Fact]
    public async Task Execute_StampsTheRunAsCompleted()
    {
        await BuildJob().Execute(Substitute.For<IJobExecutionContext>());

        JobRun run = await _eventsContext.JobRuns.SingleAsync();
        run.Status.ShouldBe(JobRunStatus.Completed);
        run.StartedAt.ShouldBe(Now);
        run.CompletedAt.ShouldNotBeNull();
        run.CompletedAt!.Value.ShouldBe(Now);
    }

    [Fact]
    public async Task Execute_StampsTheRunWhenTheHandlerThrows()
    {
        _handler.Throw = new InvalidOperationException("handler exploded");

        await BuildJob().Execute(Substitute.For<IJobExecutionContext>());

        JobRun run = await _eventsContext.JobRuns.SingleAsync();
        run.Status.ShouldBe(JobRunStatus.Failed);
        run.CompletedAt!.Value.ShouldBe(Now);
        run.ErrorMessage.ShouldBe("handler exploded");
    }

    [Fact]
    public async Task Execute_WhenTheHandlerThrows_BroadcastsTheFinishedStatus()
    {
        _handler.Throw = new InvalidOperationException("handler exploded");

        await BuildJob().Execute(Substitute.For<IJobExecutionContext>());

        // One broadcast when the run starts, one when it finishes.
        await _clientProxy.Received(2).SendCoreAsync("JobStatusUpdate", Arg.Any<object?[]>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Execute_WhenTheFinalSaveThrows_StillBroadcastsTheFinishedStatus()
    {
        _handler.OnExecute = () =>
        {
            _eventsContext.Dispose();
            return Task.CompletedTask;
        };

        await Should.ThrowAsync<ObjectDisposedException>(() => BuildJob().Execute(Substitute.For<IJobExecutionContext>()));

        await _clientProxy.Received(2).SendCoreAsync("JobStatusUpdate", Arg.Any<object?[]>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Execute_WhenTheRunRowIsGone_StillBroadcastsTheFinishedStatus()
    {
        _handler.OnExecute = async () =>
        {
            await _eventsContext.JobRuns.ExecuteDeleteAsync();
            _eventsContext.ChangeTracker.Clear();
        };

        await BuildJob().Execute(Substitute.For<IJobExecutionContext>());

        (await _eventsContext.JobRuns.AnyAsync()).ShouldBeFalse();
        await _clientProxy.Received(2).SendCoreAsync("JobStatusUpdate", Arg.Any<object?[]>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Execute_WhenTheShutdownCancelsTheHandler_SavesFailedWithTheStopMessage()
    {
        using CancellationTokenSource cts = new();
        _handler.OnExecute = () =>
        {
            cts.Cancel();
            return Task.FromException(new OperationCanceledException(cts.Token));
        };
        IJobExecutionContext context = Substitute.For<IJobExecutionContext>();
        context.CancellationToken.Returns(cts.Token);

        await BuildJob().Execute(context);

        JobRun run = await _eventsContext.JobRuns.SingleAsync();
        run.Status.ShouldBe(JobRunStatus.Failed);
        run.ErrorMessage.ShouldBe("Stopped because Cleanuparr is shutting down");
        run.CompletedAt.ShouldNotBeNull();

        List<object?[]> logs = _logger.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == "Log")
            .Select(call => call.GetArguments())
            .ToList();
        logs.Any(args => args[0] is LogLevel level && level == LogLevel.Information
                && args[2]?.ToString()?.Contains("Stopped because Cleanuparr is shutting down") == true
                && args[3] is null)
            .ShouldBeTrue();
        logs.Any(args => args[0] is LogLevel level && level == LogLevel.Error).ShouldBeFalse();
    }

    [Fact]
    public async Task Execute_WhenACancellationIsNotFromShutdown_LogsErrorAndKeepsTheMessage()
    {
        _handler.Throw = new OperationCanceledException("http timeout");

        await BuildJob().Execute(Substitute.For<IJobExecutionContext>());

        JobRun run = await _eventsContext.JobRuns.SingleAsync();
        run.Status.ShouldBe(JobRunStatus.Failed);
        run.ErrorMessage.ShouldBe("http timeout");
        _logger.ReceivedCalls()
            .Any(call => call.GetMethodInfo().Name == "Log"
                && call.GetArguments()[0] is LogLevel level && level == LogLevel.Error)
            .ShouldBeTrue();
    }

    [Fact]
    public async Task Execute_WhenTheHandlerSucceeds_LeavesErrorMessageEmpty()
    {
        await BuildJob().Execute(Substitute.For<IJobExecutionContext>());

        JobRun run = await _eventsContext.JobRuns.SingleAsync();
        run.ErrorMessage.ShouldBeNull();
    }

    [Fact]
    public async Task Execute_CapturesDryRunOnceForTheWholeRun()
    {
        GeneralConfig config = await _dataContext.GeneralConfigs.SingleAsync();
        config.DryRun = true;
        await _dataContext.SaveChangesAsync();

        await BuildJob().Execute(Substitute.For<IJobExecutionContext>());

        _handler.ObservedDryRun.ShouldBe(true);
    }

    [Fact]
    public async Task Execute_ManualRunTrigger_MarksTheRunAsManual()
    {
        IJobExecutionContext context = Substitute.For<IJobExecutionContext>();
        ITrigger trigger = Substitute.For<ITrigger>();
        trigger.JobDataMap.Returns(new JobDataMap { [ContextProvider.ManualRunKey] = true });
        context.Trigger.Returns(trigger);

        await BuildJob().Execute(context);

        _handler.ObservedManualRun.ShouldBeTrue();
    }

    [Fact]
    public async Task Execute_ScheduledTrigger_LeavesTheRunNonManual()
    {
        await BuildJob().Execute(Substitute.For<IJobExecutionContext>());

        _handler.ObservedManualRun.ShouldBeFalse();
    }

    [Fact]
    public async Task Execute_DoesNotStickWhenTheRunStartedLive()
    {
        GeneralConfig config = await _dataContext.GeneralConfigs.SingleAsync();
        config.DryRun = false;
        await _dataContext.SaveChangesAsync();

        await BuildJob().Execute(Substitute.For<IJobExecutionContext>());

        _handler.ObservedDryRun.ShouldBe(false);
    }

    [Fact]
    public async Task Execute_WhenRunStartedDry_RequestsAPurgeOnceFinished()
    {
        GeneralConfig config = await _dataContext.GeneralConfigs.SingleAsync();
        config.DryRun = true;
        await _dataContext.SaveChangesAsync();

        await BuildJob().Execute(Substitute.For<IJobExecutionContext>());

        (await _dryRunActivity.WaitForPurgeRequestAsync(CancellationToken.None)).ShouldBeTrue();
    }

    [Fact]
    public async Task Execute_WhenRunStartedLive_RequestsNoPurge()
    {
        GeneralConfig config = await _dataContext.GeneralConfigs.SingleAsync();
        config.DryRun = false;
        await _dataContext.SaveChangesAsync();

        await BuildJob().Execute(Substitute.For<IJobExecutionContext>());

        Task<bool> waitTask = _dryRunActivity.WaitForPurgeRequestAsync(CancellationToken.None).AsTask();
        await Task.Yield();

        waitTask.IsCompleted.ShouldBeFalse();
    }

    [Fact]
    public async Task Execute_WhenRunStartedDryAndHandlerThrows_ExitsActivity()
    {
        GeneralConfig config = await _dataContext.GeneralConfigs.SingleAsync();
        config.DryRun = true;
        await _dataContext.SaveChangesAsync();
        _handler.Throw = new InvalidOperationException("handler exploded");

        await BuildJob().Execute(Substitute.For<IJobExecutionContext>());

        _dryRunActivity.IsActive.ShouldBeFalse();
    }

    [Fact]
    public async Task Execute_WhenRunStartedLive_NeverEntersActivity()
    {
        GeneralConfig config = await _dataContext.GeneralConfigs.SingleAsync();
        config.DryRun = false;
        await _dataContext.SaveChangesAsync();
        bool activeDuringExecution = false;
        _handler.OnExecute = () =>
        {
            activeDuringExecution = _dryRunActivity.IsActive;
            return Task.CompletedTask;
        };

        await BuildJob().Execute(Substitute.For<IJobExecutionContext>());

        activeDuringExecution.ShouldBeFalse();
        _dryRunActivity.IsActive.ShouldBeFalse();
    }

    /// <summary>
    /// Named after a <see cref="JobType"/> member because the job parses its type name.
    /// </summary>
    public sealed class Seeker : IHandler
    {
        public Exception? Throw { get; set; }

        public bool ObservedDryRun { get; private set; }

        public bool ObservedManualRun { get; private set; }

        public Func<Task>? OnExecute { get; set; }

        public async Task ExecuteAsync(CancellationToken cancellationToken = default)
        {
            ObservedDryRun = ContextProvider.IsDryRunSticky();
            ObservedManualRun = ContextProvider.IsManualRun();
            if (OnExecute is not null)
            {
                await OnExecute();
            }

            if (Throw is not null)
            {
                throw Throw;
            }
        }
    }
}
