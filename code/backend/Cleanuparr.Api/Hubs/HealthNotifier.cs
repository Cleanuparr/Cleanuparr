using Cleanuparr.Infrastructure.Health;
using Cleanuparr.Infrastructure.Realtime;
using Microsoft.AspNetCore.SignalR;

namespace Cleanuparr.Api.Hubs;

/// <inheritdoc cref="IHealthNotifier" />
public sealed class HealthNotifier : IHealthNotifier
{
    private readonly IHubContext<AppHub> _appHub;
    private readonly IHubContext<HealthStatusHub> _healthStatusHub;

    public HealthNotifier(IHubContext<AppHub> appHub, IHubContext<HealthStatusHub> healthStatusHub)
    {
        _appHub = appHub;
        _healthStatusHub = healthStatusHub;
    }

    /// <inheritdoc />
    public Task NotifyHealthStatusChangedAsync(HealthStatus status)
    {
        return SendAsync("HealthStatusChanged", status);
    }

    /// <inheritdoc />
    public Task NotifyArrHealthChangedAsync(ArrHealthStatus status)
    {
        return SendAsync("ArrHealthStatusChanged", status);
    }

    /// <inheritdoc />
    public Task NotifyClientDegradedAsync(HealthStatus status)
    {
        return SendAsync("ClientDegraded", status);
    }

    /// <inheritdoc />
    public Task NotifyClientRecoveredAsync(HealthStatus status)
    {
        return SendAsync("ClientRecovered", status);
    }

    /// <inheritdoc />
    public Task NotifyClientRemovedAsync(Guid clientId)
    {
        return SendAsync("ClientRemoved", clientId);
    }

    /// <inheritdoc />
    public Task NotifyArrInstanceRemovedAsync(Guid instanceId)
    {
        return SendAsync("ArrInstanceRemoved", instanceId);
    }

    // HealthStatusHub stays fed for external subscribers.
    private Task SendAsync(string method, object payload)
    {
        return Task.WhenAll(
            _appHub.Clients.All.SendAsync(method, payload),
            _healthStatusHub.Clients.All.SendAsync(method, payload));
    }
}
