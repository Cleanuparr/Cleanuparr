using Cleanuparr.Infrastructure.Events.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Health;

/// <summary>
/// Service that records health state changes as events and sends the matching notifications
/// </summary>
public class HealthNotificationDispatcher : IHostedService
{
    private readonly ILogger<HealthNotificationDispatcher> _logger;
    private readonly IHealthCheckService _healthCheckService;
    private readonly IServiceScopeFactory _scopeFactory;

    /// <summary>
    /// Initializes a new instance of the <see cref="HealthNotificationDispatcher"/> class
    /// </summary>
    /// <param name="logger">The logger</param>
    /// <param name="healthCheckService">The health check service</param>
    /// <param name="scopeFactory">The scope factory, since the event publisher is scoped</param>
    public HealthNotificationDispatcher(
        ILogger<HealthNotificationDispatcher> logger,
        IHealthCheckService healthCheckService,
        IServiceScopeFactory scopeFactory)
    {
        _logger = logger;
        _healthCheckService = healthCheckService;
        _scopeFactory = scopeFactory;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _healthCheckService.ClientHealthChanged += OnClientHealthChanged;
        _healthCheckService.ArrInstanceHealthChanged += OnArrInstanceHealthChanged;

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _healthCheckService.ClientHealthChanged -= OnClientHealthChanged;
        _healthCheckService.ArrInstanceHealthChanged -= OnArrInstanceHealthChanged;

        return Task.CompletedTask;
    }

    private async void OnClientHealthChanged(object? sender, ClientHealthChangedEventArgs e)
    {
        // An empty name means the client is gone from the configuration
        if ((!e.IsDegraded && !e.IsRecovered) || string.IsNullOrEmpty(e.Status.ClientName))
        {
            return;
        }

        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            IEventPublisher eventPublisher = scope.ServiceProvider.GetRequiredService<IEventPublisher>();

            await eventPublisher.PublishDownloadClientHealthChanged(e.Status, e.IsRecovered);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error publishing health change for client {ClientId}", e.ClientId);
        }
    }

    private async void OnArrInstanceHealthChanged(object? sender, ArrInstanceHealthChangedEventArgs e)
    {
        if ((!e.IsDegraded && !e.IsRecovered) || string.IsNullOrEmpty(e.Status.InstanceName))
        {
            return;
        }

        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            IEventPublisher eventPublisher = scope.ServiceProvider.GetRequiredService<IEventPublisher>();

            await eventPublisher.PublishArrHealthChanged(e.Status, e.IsRecovered);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error publishing health change for arr instance {InstanceId}", e.InstanceId);
        }
    }
}
