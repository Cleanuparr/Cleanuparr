using Cleanuparr.Api.Contracts.Responses;
using Cleanuparr.Api.Hubs;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Infrastructure.Health;
using Cleanuparr.Infrastructure.Services;
using Cleanuparr.Infrastructure.Services.Interfaces;
using Cleanuparr.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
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
}
