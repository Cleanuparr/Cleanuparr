using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Events.Interfaces;
using Cleanuparr.Infrastructure.Health;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Health;

public sealed class HealthNotificationDispatcherTests
{
    private readonly IHealthCheckService _healthCheckService = Substitute.For<IHealthCheckService>();
    private readonly IEventPublisher _eventPublisher = Substitute.For<IEventPublisher>();

    [Fact]
    public async Task A_client_that_goes_down_is_published_as_unreachable()
    {
        await StartDispatcher();
        HealthStatus status = ClientStatus(isHealthy: false);

        _healthCheckService.ClientHealthChanged += Raise.EventWith(
            new ClientHealthChangedEventArgs(status.ClientId, status, ClientStatus(isHealthy: true)));

        await _eventPublisher.Received(1).PublishDownloadClientHealthChanged(status, false);
    }

    [Fact]
    public async Task A_client_that_comes_back_is_published_as_recovered()
    {
        await StartDispatcher();
        HealthStatus status = ClientStatus(isHealthy: true);

        _healthCheckService.ClientHealthChanged += Raise.EventWith(
            new ClientHealthChangedEventArgs(status.ClientId, status, ClientStatus(isHealthy: false)));

        await _eventPublisher.Received(1).PublishDownloadClientHealthChanged(status, true);
    }

    [Fact]
    public async Task A_client_that_is_healthy_on_its_first_check_publishes_nothing()
    {
        await StartDispatcher();
        HealthStatus status = ClientStatus(isHealthy: true);

        _healthCheckService.ClientHealthChanged += Raise.EventWith(
            new ClientHealthChangedEventArgs(status.ClientId, status, null));

        await _eventPublisher.DidNotReceiveWithAnyArgs().PublishDownloadClientHealthChanged(default!, default);
    }

    [Fact]
    public async Task A_client_that_is_down_on_its_first_check_is_published_as_unreachable()
    {
        await StartDispatcher();
        HealthStatus status = ClientStatus(isHealthy: false);

        _healthCheckService.ClientHealthChanged += Raise.EventWith(
            new ClientHealthChangedEventArgs(status.ClientId, status, null));

        await _eventPublisher.Received(1).PublishDownloadClientHealthChanged(status, false);
    }

    [Fact]
    public async Task An_arr_instance_that_goes_down_is_published_as_unreachable()
    {
        await StartDispatcher();
        ArrHealthStatus status = ArrStatus(isHealthy: false);

        _healthCheckService.ArrInstanceHealthChanged += Raise.EventWith(
            new ArrInstanceHealthChangedEventArgs(status.InstanceId, status, ArrStatus(isHealthy: true)));

        await _eventPublisher.Received(1).PublishArrHealthChanged(status, false);
    }

    [Fact]
    public async Task An_arr_instance_that_comes_back_is_published_as_recovered()
    {
        await StartDispatcher();
        ArrHealthStatus status = ArrStatus(isHealthy: true);

        _healthCheckService.ArrInstanceHealthChanged += Raise.EventWith(
            new ArrInstanceHealthChangedEventArgs(status.InstanceId, status, ArrStatus(isHealthy: false)));

        await _eventPublisher.Received(1).PublishArrHealthChanged(status, true);
    }

    [Fact]
    public async Task An_arr_instance_that_is_healthy_on_its_first_check_publishes_nothing()
    {
        await StartDispatcher();
        ArrHealthStatus status = ArrStatus(isHealthy: true);

        _healthCheckService.ArrInstanceHealthChanged += Raise.EventWith(
            new ArrInstanceHealthChangedEventArgs(status.InstanceId, status, null));

        await _eventPublisher.DidNotReceiveWithAnyArgs().PublishArrHealthChanged(default!, default);
    }

    [Fact]
    public async Task A_client_that_stays_down_publishes_nothing()
    {
        await StartDispatcher();
        HealthStatus status = ClientStatus(isHealthy: false);

        _healthCheckService.ClientHealthChanged += Raise.EventWith(
            new ClientHealthChangedEventArgs(status.ClientId, status, ClientStatus(isHealthy: false)));

        await _eventPublisher.DidNotReceiveWithAnyArgs().PublishDownloadClientHealthChanged(default!, default);
    }

    [Fact]
    public async Task An_arr_instance_that_stays_down_publishes_nothing()
    {
        await StartDispatcher();
        ArrHealthStatus status = ArrStatus(isHealthy: false);

        _healthCheckService.ArrInstanceHealthChanged += Raise.EventWith(
            new ArrInstanceHealthChangedEventArgs(status.InstanceId, status, ArrStatus(isHealthy: false)));

        await _eventPublisher.DidNotReceiveWithAnyArgs().PublishArrHealthChanged(default!, default);
    }

    [Fact]
    public async Task A_down_client_without_a_name_publishes_nothing()
    {
        await StartDispatcher();
        HealthStatus status = ClientStatus(isHealthy: false);
        status.ClientName = string.Empty;

        _healthCheckService.ClientHealthChanged += Raise.EventWith(
            new ClientHealthChangedEventArgs(status.ClientId, status, null));

        await _eventPublisher.DidNotReceiveWithAnyArgs().PublishDownloadClientHealthChanged(default!, default);
    }

    [Fact]
    public async Task A_down_arr_instance_without_a_name_publishes_nothing()
    {
        await StartDispatcher();
        ArrHealthStatus status = ArrStatus(isHealthy: false);
        status.InstanceName = string.Empty;

        _healthCheckService.ArrInstanceHealthChanged += Raise.EventWith(
            new ArrInstanceHealthChangedEventArgs(status.InstanceId, status, null));

        await _eventPublisher.DidNotReceiveWithAnyArgs().PublishArrHealthChanged(default!, default);
    }

    [Fact]
    public async Task A_failing_publisher_does_not_throw_into_the_health_check()
    {
        await StartDispatcher();
        _eventPublisher
            .PublishArrHealthChanged(Arg.Any<ArrHealthStatus>(), Arg.Any<bool>())
            .Returns(Task.FromException(new InvalidOperationException("db locked")));
        ArrHealthStatus status = ArrStatus(isHealthy: false);

        Should.NotThrow(() => _healthCheckService.ArrInstanceHealthChanged += Raise.EventWith(
            new ArrInstanceHealthChangedEventArgs(status.InstanceId, status, ArrStatus(isHealthy: true))));

        await _eventPublisher.Received(1).PublishArrHealthChanged(status, false);
    }

    [Fact]
    public async Task A_failing_publisher_does_not_throw_into_the_client_health_check()
    {
        await StartDispatcher();
        _eventPublisher
            .PublishDownloadClientHealthChanged(Arg.Any<HealthStatus>(), Arg.Any<bool>())
            .Returns(Task.FromException(new InvalidOperationException("db locked")));
        HealthStatus status = ClientStatus(isHealthy: false);

        Should.NotThrow(() => _healthCheckService.ClientHealthChanged += Raise.EventWith(
            new ClientHealthChangedEventArgs(status.ClientId, status, ClientStatus(isHealthy: true))));

        await _eventPublisher.Received(1).PublishDownloadClientHealthChanged(status, false);
    }

    [Fact]
    public async Task Stopping_unsubscribes_from_both_events()
    {
        HealthNotificationDispatcher dispatcher = BuildDispatcher();
        await dispatcher.StartAsync(CancellationToken.None);
        await dispatcher.StopAsync(CancellationToken.None);
        HealthStatus clientStatus = ClientStatus(isHealthy: false);
        ArrHealthStatus arrStatus = ArrStatus(isHealthy: false);

        _healthCheckService.ClientHealthChanged += Raise.EventWith(
            new ClientHealthChangedEventArgs(clientStatus.ClientId, clientStatus, null));
        _healthCheckService.ArrInstanceHealthChanged += Raise.EventWith(
            new ArrInstanceHealthChangedEventArgs(arrStatus.InstanceId, arrStatus, null));

        await _eventPublisher.DidNotReceiveWithAnyArgs().PublishDownloadClientHealthChanged(default!, default);
        await _eventPublisher.DidNotReceiveWithAnyArgs().PublishArrHealthChanged(default!, default);
    }

    private async Task StartDispatcher()
    {
        await BuildDispatcher().StartAsync(CancellationToken.None);
    }

    private HealthNotificationDispatcher BuildDispatcher()
    {
        ServiceProvider provider = new ServiceCollection()
            .AddScoped(_ => _eventPublisher)
            .BuildServiceProvider();

        return new HealthNotificationDispatcher(
            NullLogger<HealthNotificationDispatcher>.Instance,
            _healthCheckService,
            provider.GetRequiredService<IServiceScopeFactory>());
    }

    private static HealthStatus ClientStatus(bool isHealthy) => new()
    {
        ClientId = ClientId,
        ClientName = "qbit",
        ClientTypeName = DownloadClientTypeName.qBittorrent,
        IsHealthy = isHealthy,
    };

    private static ArrHealthStatus ArrStatus(bool isHealthy) => new()
    {
        InstanceId = InstanceId,
        InstanceName = "main",
        InstanceType = InstanceType.Sonarr,
        IsHealthy = isHealthy,
    };

    private static readonly Guid ClientId = Guid.NewGuid();
    private static readonly Guid InstanceId = Guid.NewGuid();
}
