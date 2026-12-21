using Cleanuparr.Infrastructure.Health;
using Cleanuparr.Infrastructure.Realtime;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Health;

public sealed class HealthStatusBroadcasterTests
{
    private readonly IHealthCheckService _healthCheckService = Substitute.For<IHealthCheckService>();
    private readonly IHealthNotifier _healthNotifier = Substitute.For<IHealthNotifier>();

    [Fact]
    public async Task A_dropped_client_is_broadcast_to_every_connection()
    {
        Guid clientId = Guid.NewGuid();

        HealthStatusBroadcaster broadcaster = BuildBroadcaster();
        await broadcaster.StartAsync(CancellationToken.None);

        _healthCheckService.ClientHealthRemoved += Raise.EventWith(new ClientHealthRemovedEventArgs(clientId));

        await _healthNotifier.Received(1).NotifyClientRemovedAsync(clientId);
    }

    [Fact]
    public async Task Stopping_unsubscribes_from_removals()
    {
        HealthStatusBroadcaster broadcaster = BuildBroadcaster();
        await broadcaster.StartAsync(CancellationToken.None);
        await broadcaster.StopAsync(CancellationToken.None);

        _healthCheckService.ClientHealthRemoved += Raise.EventWith(new ClientHealthRemovedEventArgs(Guid.NewGuid()));

        await _healthNotifier.DidNotReceive().NotifyClientRemovedAsync(Arg.Any<Guid>());
    }

    [Fact]
    public async Task A_dropped_arr_instance_is_broadcast_to_every_connection()
    {
        Guid instanceId = Guid.NewGuid();

        HealthStatusBroadcaster broadcaster = BuildBroadcaster();
        await broadcaster.StartAsync(CancellationToken.None);

        _healthCheckService.ArrInstanceHealthRemoved += Raise.EventWith(new ArrInstanceHealthRemovedEventArgs(instanceId));

        await _healthNotifier.Received(1).NotifyArrInstanceRemovedAsync(instanceId);
    }

    [Fact]
    public async Task Stopping_unsubscribes_from_arr_removals()
    {
        HealthStatusBroadcaster broadcaster = BuildBroadcaster();
        await broadcaster.StartAsync(CancellationToken.None);
        await broadcaster.StopAsync(CancellationToken.None);

        _healthCheckService.ArrInstanceHealthRemoved += Raise.EventWith(new ArrInstanceHealthRemovedEventArgs(Guid.NewGuid()));

        await _healthNotifier.DidNotReceive().NotifyArrInstanceRemovedAsync(Arg.Any<Guid>());
    }

    [Fact]
    public async Task A_first_sweep_of_a_healthy_client_only_broadcasts_the_status()
    {
        HealthStatus status = BuildStatus(isHealthy: true);

        HealthStatusBroadcaster broadcaster = BuildBroadcaster();
        await broadcaster.StartAsync(CancellationToken.None);

        _healthCheckService.ClientHealthChanged +=
            Raise.EventWith(new ClientHealthChangedEventArgs(status.ClientId, status, previousStatus: null));

        await _healthNotifier.Received(1).NotifyHealthStatusChangedAsync(status);
        await _healthNotifier.DidNotReceive().NotifyClientDegradedAsync(Arg.Any<HealthStatus>());
        await _healthNotifier.DidNotReceive().NotifyClientRecoveredAsync(Arg.Any<HealthStatus>());
    }

    [Fact]
    public async Task A_client_turning_unhealthy_is_broadcast_as_degraded()
    {
        HealthStatus status = BuildStatus(isHealthy: false);

        HealthStatusBroadcaster broadcaster = BuildBroadcaster();
        await broadcaster.StartAsync(CancellationToken.None);

        _healthCheckService.ClientHealthChanged +=
            Raise.EventWith(new ClientHealthChangedEventArgs(status.ClientId, status, BuildStatus(isHealthy: true)));

        await _healthNotifier.Received(1).NotifyHealthStatusChangedAsync(status);
        await _healthNotifier.Received(1).NotifyClientDegradedAsync(status);
        await _healthNotifier.DidNotReceive().NotifyClientRecoveredAsync(Arg.Any<HealthStatus>());
    }

    [Fact]
    public async Task A_client_turning_healthy_again_is_broadcast_as_recovered()
    {
        HealthStatus status = BuildStatus(isHealthy: true);

        HealthStatusBroadcaster broadcaster = BuildBroadcaster();
        await broadcaster.StartAsync(CancellationToken.None);

        _healthCheckService.ClientHealthChanged +=
            Raise.EventWith(new ClientHealthChangedEventArgs(status.ClientId, status, BuildStatus(isHealthy: false)));

        await _healthNotifier.Received(1).NotifyHealthStatusChangedAsync(status);
        await _healthNotifier.Received(1).NotifyClientRecoveredAsync(status);
        await _healthNotifier.DidNotReceive().NotifyClientDegradedAsync(Arg.Any<HealthStatus>());
    }

    [Fact]
    public async Task Stopping_unsubscribes_from_health_changes()
    {
        HealthStatusBroadcaster broadcaster = BuildBroadcaster();
        await broadcaster.StartAsync(CancellationToken.None);
        await broadcaster.StopAsync(CancellationToken.None);

        HealthStatus status = BuildStatus(isHealthy: false);
        _healthCheckService.ClientHealthChanged +=
            Raise.EventWith(new ClientHealthChangedEventArgs(status.ClientId, status, previousStatus: null));

        await _healthNotifier.DidNotReceive().NotifyHealthStatusChangedAsync(Arg.Any<HealthStatus>());
    }

    [Fact]
    public async Task An_arr_health_change_is_broadcast_to_every_connection()
    {
        ArrHealthStatus status = new() { InstanceId = Guid.NewGuid(), InstanceName = "main", IsHealthy = false };

        HealthStatusBroadcaster broadcaster = BuildBroadcaster();
        await broadcaster.StartAsync(CancellationToken.None);

        _healthCheckService.ArrInstanceHealthChanged +=
            Raise.EventWith(new ArrInstanceHealthChangedEventArgs(status.InstanceId, status, previousStatus: null));

        await _healthNotifier.Received(1).NotifyArrHealthChangedAsync(status);
    }

    [Fact]
    public async Task Stopping_unsubscribes_from_arr_health_changes()
    {
        HealthStatusBroadcaster broadcaster = BuildBroadcaster();
        await broadcaster.StartAsync(CancellationToken.None);
        await broadcaster.StopAsync(CancellationToken.None);

        ArrHealthStatus status = new() { InstanceId = Guid.NewGuid(), IsHealthy = false };
        _healthCheckService.ArrInstanceHealthChanged +=
            Raise.EventWith(new ArrInstanceHealthChangedEventArgs(status.InstanceId, status, previousStatus: null));

        await _healthNotifier.DidNotReceive().NotifyArrHealthChangedAsync(Arg.Any<ArrHealthStatus>());
    }

    [Fact]
    public async Task A_failing_arr_broadcast_is_logged_instead_of_thrown()
    {
        ILogger<HealthStatusBroadcaster> logger = Substitute.For<ILogger<HealthStatusBroadcaster>>();
        _healthNotifier
            .NotifyArrHealthChangedAsync(Arg.Any<ArrHealthStatus>())
            .Returns(Task.FromException(new InvalidOperationException("hub down")));
        ArrHealthStatus status = new() { InstanceId = Guid.NewGuid(), InstanceName = "main", IsHealthy = false };

        HealthStatusBroadcaster broadcaster = new(logger, _healthCheckService, _healthNotifier);
        await broadcaster.StartAsync(CancellationToken.None);

        Should.NotThrow(() => _healthCheckService.ArrInstanceHealthChanged +=
            Raise.EventWith(new ArrInstanceHealthChangedEventArgs(status.InstanceId, status, previousStatus: null)));

        logger.HasLogContaining(LogLevel.Error, "Error broadcasting health status change for arr instance").ShouldBeTrue();
    }

    private static HealthStatus BuildStatus(bool isHealthy) => new()
    {
        ClientId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
        ClientName = "qbit",
        IsHealthy = isHealthy,
        LastChecked = DateTimeOffset.UnixEpoch,
    };

    private HealthStatusBroadcaster BuildBroadcaster() =>
        new(NullLogger<HealthStatusBroadcaster>.Instance, _healthCheckService, _healthNotifier);
}
