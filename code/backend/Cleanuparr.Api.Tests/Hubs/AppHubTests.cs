using System.Collections;
using Cleanuparr.Api.Contracts.Responses;
using Cleanuparr.Api.Features.Logging.Contracts.Responses;
using Cleanuparr.Api.Hubs;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Health;
using Cleanuparr.Infrastructure.Logging;
using Cleanuparr.Infrastructure.Services;
using Cleanuparr.Infrastructure.Services.Interfaces;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Events;
using Cleanuparr.Persistence.Models.State;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Serilog.Events;
using Serilog.Parsing;
using Shouldly;
using Xunit;

namespace Cleanuparr.Api.Tests.Hubs;

public sealed class AppHubTests : IDisposable
{
    private readonly EventsContext _eventsContext = ConfigControllerTestDataFactory.CreateEventsContext();
    private readonly IHealthCheckService _healthCheckService = Substitute.For<IHealthCheckService>();
    private readonly AppStatusSnapshot _snapshot = new();
    private readonly ISingleClientProxy _caller = Substitute.For<ISingleClientProxy>();
    private readonly AppHub _hub;

    public AppHubTests()
    {
        IHubCallerClients clients = Substitute.For<IHubCallerClients>();
        clients.Caller.Returns(_caller);

        _hub = new AppHub(
            _eventsContext,
            NullLogger<AppHub>.Instance,
            _snapshot,
            Substitute.For<IJobManagementService>(),
            _healthCheckService)
        {
            Clients = clients,
            Context = Substitute.For<HubCallerContext>(),
        };
    }

    public void Dispose()
    {
        _hub.Dispose();
        _eventsContext.Dispose();
    }

    [Fact]
    public async Task OnConnected_SendsTheHealthSnapshotToTheCaller()
    {
        // Arrange
        HealthStatus client = new() { ClientId = Guid.NewGuid(), ClientName = "qbit", IsHealthy = true };
        _healthCheckService.GetAllClientHealth().Returns(new Dictionary<Guid, HealthStatus> { [client.ClientId] = client });
        _healthCheckService.GetAllArrInstanceHealth().Returns(new Dictionary<Guid, ArrHealthStatus>());

        // Act
        await _hub.OnConnectedAsync();

        // Assert
        await _caller.Received(1).SendCoreAsync(
            "HealthSnapshot",
            Arg.Is<object?[]>(args => args.Length == 1 && args[0] is HealthSnapshotResponse),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OnConnected_WithoutKnownVersions_SkipsTheAppStatus()
    {
        // Arrange
        _healthCheckService.GetAllClientHealth().Returns(new Dictionary<Guid, HealthStatus>());
        _healthCheckService.GetAllArrInstanceHealth().Returns(new Dictionary<Guid, ArrHealthStatus>());

        // Act
        await _hub.OnConnectedAsync();

        // Assert
        await _caller.DidNotReceive().SendCoreAsync("AppStatusUpdated", Arg.Any<object?[]>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OnConnected_WithAKnownVersion_SendsTheAppStatus()
    {
        // Arrange
        _snapshot.UpdateCurrentVersion("v1.0.0", out _);
        _healthCheckService.GetAllClientHealth().Returns(new Dictionary<Guid, HealthStatus>());
        _healthCheckService.GetAllArrInstanceHealth().Returns(new Dictionary<Guid, ArrHealthStatus>());

        // Act
        await _hub.OnConnectedAsync();

        // Assert
        await _caller.Received(1).SendCoreAsync("AppStatusUpdated", Arg.Any<object?[]>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(2, 2)]
    [InlineData(500, 100)]
    public async Task GetRecentEvents_KeepsTheCountWithinTheCap(int count, int expected)
    {
        // Arrange
        for (int i = 0; i < 101; i++)
        {
            _eventsContext.Events.Add(new AppEvent
            {
                EventType = EventType.StalledStrike,
                Message = $"event {i}",
                Severity = EventSeverity.Information,
            });
        }

        await _eventsContext.SaveChangesAsync();

        // Act
        await _hub.GetRecentEvents(count);

        // Assert
        await AssertSentAsync("EventsReceived", expected);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(2, 2)]
    [InlineData(500, 100)]
    public async Task GetRecentManualEvents_KeepsTheCountWithinTheCap(int count, int expected)
    {
        // Arrange
        for (int i = 0; i < 101; i++)
        {
            _eventsContext.ManualEvents.Add(new ManualEvent
            {
                Message = $"manual event {i}",
                Severity = EventSeverity.Warning,
                Type = ManualEventType.RecurringDownload,
            });
        }

        await _eventsContext.SaveChangesAsync();

        // Act
        await _hub.GetRecentManualEvents(count);

        // Assert
        await AssertSentAsync("ManualEventsReceived", expected);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(2, 2)]
    [InlineData(500, 50)]
    public async Task GetRecentStrikes_KeepsTheCountWithinTheCap(int count, int expected)
    {
        // Arrange
        JobRun jobRun = new() { Id = Guid.NewGuid(), Type = JobType.QueueCleaner };
        DownloadItem downloadItem = new() { DownloadId = "hash", Title = "download" };
        for (int i = 0; i < 51; i++)
        {
            _eventsContext.Strikes.Add(new Strike
            {
                DownloadItem = downloadItem,
                JobRun = jobRun,
                Type = StrikeType.Stalled,
            });
        }

        await _eventsContext.SaveChangesAsync();

        // Act
        await _hub.GetRecentStrikes(count);

        // Assert
        await AssertSentAsync("StrikesReceived", expected);
    }

    [Fact]
    public async Task GetRecentLogs_SendsTheBufferedLogLines()
    {
        string firstMarker = $"recent-log-{Guid.NewGuid():N}";
        string secondMarker = $"recent-log-{Guid.NewGuid():N}";
        MessageTemplateParser parser = new();
        RealtimeLogSink.Instance.Emit(new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Information, null, parser.Parse(firstMarker), []));
        RealtimeLogSink.Instance.Emit(new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Warning, null, parser.Parse(secondMarker), []));

        await _hub.GetRecentLogs();

        await _caller.Received(1).SendCoreAsync(
            "LogsReceived",
            Arg.Is<object?[]>(args => ContainsRecentLogs(args, firstMarker, secondMarker)),
            Arg.Any<CancellationToken>());
    }

    private static bool ContainsRecentLogs(object?[] args, string firstMarker, string secondMarker)
    {
        if (args.Length != 1 || args[0] is not IEnumerable<LogEntryResponse> logs)
        {
            return false;
        }

        return logs.Any(entry => entry.Message == firstMarker && entry.Level == "Information") &&
               logs.Any(entry => entry.Message == secondMarker && entry.Level == "Warning");
    }

    private Task AssertSentAsync(string method, int expected) =>
        _caller.Received(1).SendCoreAsync(
            method,
            Arg.Is<object?[]>(args => args.Length == 1 && ((ICollection)args[0]!).Count == expected),
            Arg.Any<CancellationToken>());
}
