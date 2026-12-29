using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Arr.Interfaces;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Health;

/// <summary>
/// Service for checking the health of download clients and arr instances
/// </summary>
public class HealthCheckService : IHealthCheckService
{
    private readonly ILogger<HealthCheckService> _logger;
    private readonly Dictionary<Guid, HealthStatus> _healthStatuses = new();
    private readonly Dictionary<Guid, ArrHealthStatus> _arrHealthStatuses = new();
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly object _lockObject = new();

    /// <summary>
    /// Occurs when a client's health status changes
    /// </summary>
    public event EventHandler<ClientHealthChangedEventArgs>? ClientHealthChanged;

    /// <summary>
    /// Occurs when an arr instance's health status changes
    /// </summary>
    public event EventHandler<ArrInstanceHealthChangedEventArgs>? ArrInstanceHealthChanged;

    /// <summary>
    /// Occurs when a client is no longer covered by the health sweep
    /// </summary>
    public event EventHandler<ClientHealthRemovedEventArgs>? ClientHealthRemoved;

    /// <summary>
    /// Occurs when an arr instance is no longer covered by the health sweep
    /// </summary>
    public event EventHandler<ArrInstanceHealthRemovedEventArgs>? ArrInstanceHealthRemoved;

    public HealthCheckService(
        ILogger<HealthCheckService> logger,
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider
    )
    {
        _logger = logger;
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public async Task<HealthStatus> CheckClientHealthAsync(Guid clientId, CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Checking health for client {ClientId}", clientId);

        string clientName = string.Empty;
        DownloadClientTypeName clientTypeName = default;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            await using var scope = _scopeFactory.CreateAsyncScope();
            await using var dataContext = scope.ServiceProvider.GetRequiredService<DataContext>();

            // Get the client configuration
            var downloadClientConfig = await dataContext.DownloadClients
                .Where(x => x.Id == clientId)
                .FirstOrDefaultAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            
            if (downloadClientConfig is null)
            {
                _logger.LogWarning("Client {ClientId} not found in configuration", clientId);
                var notFoundStatus = new HealthStatus
                {
                    ClientId = clientId,
                    IsHealthy = false,
                    LastChecked = _timeProvider.GetUtcNow(),
                    ErrorMessage = "Client not found in configuration"
                };
                
                // An id that was never configured must not count against readiness
                if (GetClientHealth(clientId) is not null)
                {
                    UpdateHealthStatus(notFoundStatus);
                }

                return notFoundStatus;
            }

            clientName = downloadClientConfig.Name;
            clientTypeName = downloadClientConfig.TypeName;

            // Get the client instance
            var downloadServiceFactory = scope.ServiceProvider.GetRequiredService<IDownloadServiceFactory>();
            var client = downloadServiceFactory.GetDownloadService(downloadClientConfig);
            
            // Execute the health check
            var healthResult = await client.HealthCheckAsync().WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            // Create health status object
            var status = new HealthStatus
            {
                ClientId = clientId,
                ClientName = downloadClientConfig.Name,
                ClientTypeName = downloadClientConfig.TypeName,
                IsHealthy = healthResult.IsHealthy,
                LastChecked = _timeProvider.GetUtcNow(),
                ErrorMessage = healthResult.ErrorMessage,
                ResponseTime = healthResult.ResponseTime
            };
            
            UpdateHealthStatus(status);
            return status;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error performing health check for client {ClientId}", clientId);
            
            var status = new HealthStatus
            {
                ClientId = clientId,
                ClientName = clientName,
                ClientTypeName = clientTypeName,
                IsHealthy = false,
                LastChecked = _timeProvider.GetUtcNow(),
                ErrorMessage = $"Error: {ex.Message}"
            };
            
            UpdateHealthStatus(status);
            return status;
        }
    }

    /// <inheritdoc />
    public async Task<IDictionary<Guid, HealthStatus>> CheckAllClientsHealthAsync(CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Checking health for all enabled clients");

        // Captured before anything is awaited: a later check replaces the instance and survives the prune.
        Dictionary<Guid, HealthStatus> knownAtStart = SnapshotClients();

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            await using var scope = _scopeFactory.CreateAsyncScope();
            await using var dataContext = scope.ServiceProvider.GetRequiredService<DataContext>();

            // Get all enabled client configurations
            var enabledClients = (await dataContext.DownloadClients
                    .Where(x => x.Enabled)
                    .ToListAsync(cancellationToken))
                .Where(x => !EnumSentinel.IsUnknown(x.TypeName) && !EnumSentinel.IsUnknown(x.Type))
                .ToList();
            var results = new Dictionary<Guid, HealthStatus>();

            // Check health of each enabled client
            foreach (var clientConfig in enabledClients)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var status = await CheckClientHealthAsync(clientConfig.Id, cancellationToken);
                results[clientConfig.Id] = status;
            }

            PruneClientHealthStatuses(knownAtStart);

            return results;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking health for all clients");
            return new Dictionary<Guid, HealthStatus>();
        }
    }

    /// <inheritdoc />
    public HealthStatus? GetClientHealth(Guid clientId)
    {
        lock (_lockObject)
        {
            return _healthStatuses.TryGetValue(clientId, out var status) ? status : null;
        }
    }

    /// <inheritdoc />
    public IDictionary<Guid, HealthStatus> GetAllClientHealth()
    {
        lock (_lockObject)
        {
            return new Dictionary<Guid, HealthStatus>(_healthStatuses);
        }
    }

    /// <inheritdoc />
    public async Task<ArrHealthStatus> CheckArrInstanceHealthAsync(Guid instanceId, CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Checking health for arr instance {InstanceId}", instanceId);

        string instanceName = string.Empty;
        InstanceType instanceType = default;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            await using var scope = _scopeFactory.CreateAsyncScope();
            await using var dataContext = scope.ServiceProvider.GetRequiredService<DataContext>();

            // Get the arr instance with its config (needed for InstanceType)
            // Load config with instances first, then find in memory (SQLite doesn't support APPLY)
            var config = await dataContext.ArrConfigs
                .Include(x => x.Instances)
                .FirstOrDefaultAsync(c => c.Instances.Any(i => i.Id == instanceId), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            var arrInstance = config is null ? null : new
            {
                Instance = config.Instances.First(i => i.Id == instanceId),
                Config = config
            };

            if (arrInstance is null)
            {
                _logger.LogWarning("Arr instance {InstanceId} not found in configuration", instanceId);
                var notFoundStatus = new ArrHealthStatus
                {
                    InstanceId = instanceId,
                    IsHealthy = false,
                    LastChecked = _timeProvider.GetUtcNow(),
                    ErrorMessage = "Arr instance not found in configuration"
                };

                // An id that was never configured must not count against readiness
                if (GetArrInstanceHealth(instanceId) is not null)
                {
                    UpdateArrHealthStatus(notFoundStatus);
                }

                return notFoundStatus;
            }

            instanceName = arrInstance.Instance.Name;
            instanceType = arrInstance.Config.Type;

            // Get the arr client and execute health check
            var healthChecker = scope.ServiceProvider.GetRequiredService<IInstanceHealthChecker>();
            await healthChecker.CheckAsync(arrInstance.Config.Type, arrInstance.Instance).WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            var status = new ArrHealthStatus
            {
                InstanceId = instanceId,
                InstanceName = arrInstance.Instance.Name,
                InstanceType = arrInstance.Config.Type,
                IsHealthy = true,
                LastChecked = _timeProvider.GetUtcNow()
            };

            UpdateArrHealthStatus(status);
            return status;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error performing health check for arr instance {InstanceId}", instanceId);

            var status = new ArrHealthStatus
            {
                InstanceId = instanceId,
                InstanceName = instanceName,
                InstanceType = instanceType,
                IsHealthy = false,
                LastChecked = _timeProvider.GetUtcNow(),
                ErrorMessage = $"Error: {ex.Message}"
            };

            UpdateArrHealthStatus(status);
            return status;
        }
    }

    /// <inheritdoc />
    public async Task<IDictionary<Guid, ArrHealthStatus>> CheckAllArrInstancesHealthAsync(CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Checking health for all enabled arr instances");

        // Captured before anything is awaited: a later check replaces the instance and survives the prune.
        Dictionary<Guid, ArrHealthStatus> knownAtStart = SnapshotArrInstances();

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            await using var scope = _scopeFactory.CreateAsyncScope();
            await using var dataContext = scope.ServiceProvider.GetRequiredService<DataContext>();

            // Get all enabled arr instances across all configs
            // Load configs with instances first, then flatten in memory (SQLite doesn't support APPLY)
            var configs = (await dataContext.ArrConfigs
                    .Include(x => x.Instances)
                    .ToListAsync(cancellationToken))
                .Where(x => !EnumSentinel.IsUnknown(x.Type))
                .ToList();

            var enabledInstances = configs
                .SelectMany(c => c.Instances
                    .Where(i => i.Enabled)
                    .Select(i => new { Instance = i, Config = c }))
                .ToList();

            var results = new Dictionary<Guid, ArrHealthStatus>();
            var healthChecker = scope.ServiceProvider.GetRequiredService<IInstanceHealthChecker>();

            foreach (var entry in enabledInstances)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    await healthChecker.CheckAsync(entry.Config.Type, entry.Instance).WaitAsync(cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();

                    var status = new ArrHealthStatus
                    {
                        InstanceId = entry.Instance.Id,
                        InstanceName = entry.Instance.Name,
                        InstanceType = entry.Config.Type,
                        IsHealthy = true,
                        LastChecked = _timeProvider.GetUtcNow()
                    };

                    UpdateArrHealthStatus(status);
                    results[entry.Instance.Id] = status;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error performing health check for arr instance {InstanceId} ({InstanceName})",
                        entry.Instance.Id, entry.Instance.Name);

                    var status = new ArrHealthStatus
                    {
                        InstanceId = entry.Instance.Id,
                        InstanceName = entry.Instance.Name,
                        InstanceType = entry.Config.Type,
                        IsHealthy = false,
                        LastChecked = _timeProvider.GetUtcNow(),
                        ErrorMessage = $"Error: {ex.Message}"
                    };

                    UpdateArrHealthStatus(status);
                    results[entry.Instance.Id] = status;
                }
            }

            PruneArrHealthStatuses(knownAtStart);

            return results;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking health for all arr instances");
            return new Dictionary<Guid, ArrHealthStatus>();
        }
    }

    /// <inheritdoc />
    public ArrHealthStatus? GetArrInstanceHealth(Guid instanceId)
    {
        lock (_lockObject)
        {
            return _arrHealthStatuses.TryGetValue(instanceId, out var status) ? status : null;
        }
    }

    /// <inheritdoc />
    public IDictionary<Guid, ArrHealthStatus> GetAllArrInstanceHealth()
    {
        lock (_lockObject)
        {
            return new Dictionary<Guid, ArrHealthStatus>(_arrHealthStatuses);
        }
    }

    private Dictionary<Guid, HealthStatus> SnapshotClients()
    {
        lock (_lockObject)
        {
            return new Dictionary<Guid, HealthStatus>(_healthStatuses);
        }
    }

    private Dictionary<Guid, ArrHealthStatus> SnapshotArrInstances()
    {
        lock (_lockObject)
        {
            return new Dictionary<Guid, ArrHealthStatus>(_arrHealthStatuses);
        }
    }

    /// <summary>
    /// Drops cached clients that have been invalidated.
    /// </summary>
    private void PruneClientHealthStatuses(Dictionary<Guid, HealthStatus> knownAtStart)
    {
        List<Guid> removed = [];

        lock (_lockObject)
        {
            foreach ((Guid clientId, HealthStatus snapshot) in knownAtStart)
            {
                if (!_healthStatuses.TryGetValue(clientId, out HealthStatus? cached)
                    || !ReferenceEquals(cached, snapshot))
                {
                    continue;
                }

                _healthStatuses.Remove(clientId);
                removed.Add(clientId);
            }
        }

        foreach (Guid clientId in removed)
        {
            _logger.LogDebug("Client {ClientId} dropped from the health cache", clientId);
            ClientHealthRemoved?.Invoke(this, new ClientHealthRemovedEventArgs(clientId));
        }
    }

    /// <summary>
    /// Drops cached arr instances that have been invalidated.
    /// </summary>
    private void PruneArrHealthStatuses(Dictionary<Guid, ArrHealthStatus> knownAtStart)
    {
        List<Guid> removed = [];

        lock (_lockObject)
        {
            foreach ((Guid instanceId, ArrHealthStatus snapshot) in knownAtStart)
            {
                if (!_arrHealthStatuses.TryGetValue(instanceId, out ArrHealthStatus? cached)
                    || !ReferenceEquals(cached, snapshot))
                {
                    continue;
                }

                _arrHealthStatuses.Remove(instanceId);
                removed.Add(instanceId);
            }
        }

        foreach (Guid instanceId in removed)
        {
            _logger.LogDebug("Arr instance {InstanceId} dropped from the health cache", instanceId);
            ArrInstanceHealthRemoved?.Invoke(this, new ArrInstanceHealthRemovedEventArgs(instanceId));
        }
    }

    private void UpdateArrHealthStatus(ArrHealthStatus newStatus)
    {
        ArrHealthStatus? previousStatus;

        lock (_lockObject)
        {
            _arrHealthStatuses.TryGetValue(newStatus.InstanceId, out previousStatus);

            // A failed config read has no name, and the dispatcher drops nameless statuses
            if (string.IsNullOrEmpty(newStatus.InstanceName) && !string.IsNullOrEmpty(previousStatus?.InstanceName))
            {
                newStatus.InstanceName = previousStatus.InstanceName;
                newStatus.InstanceType = previousStatus.InstanceType;
            }

            _arrHealthStatuses[newStatus.InstanceId] = newStatus;
        }

        // A nameless status means no named result yet, so it is no baseline
        if (string.IsNullOrEmpty(previousStatus?.InstanceName) && !string.IsNullOrEmpty(newStatus.InstanceName))
        {
            previousStatus = null;
        }

        bool isStateChange = previousStatus == null ||
                             previousStatus.IsHealthy != newStatus.IsHealthy;
        bool isDetailChange = previousStatus != null &&
                              (previousStatus.ErrorMessage != newStatus.ErrorMessage ||
                               previousStatus.InstanceName != newStatus.InstanceName);

        if (isStateChange || isDetailChange)
        {
            if (isStateChange)
            {
                _logger.LogInformation(
                    "Arr instance {InstanceId} ({InstanceName}) health changed: {Status}",
                    newStatus.InstanceId,
                    newStatus.InstanceName,
                    newStatus.IsHealthy ? "Healthy" : "Unhealthy");
            }

            ArrInstanceHealthChanged?.Invoke(this, new ArrInstanceHealthChangedEventArgs(
                newStatus.InstanceId,
                newStatus,
                previousStatus));
        }
    }

    private void UpdateHealthStatus(HealthStatus newStatus)
    {
        HealthStatus? previousStatus;
        
        lock (_lockObject)
        {
            // Get previous status for comparison
            _healthStatuses.TryGetValue(newStatus.ClientId, out previousStatus);

            // A failed config read has no name, and the dispatcher drops nameless statuses
            if (string.IsNullOrEmpty(newStatus.ClientName) && !string.IsNullOrEmpty(previousStatus?.ClientName))
            {
                newStatus.ClientName = previousStatus.ClientName;
                newStatus.ClientTypeName = previousStatus.ClientTypeName;
            }
            
            // Update status
            _healthStatuses[newStatus.ClientId] = newStatus;
        }
        
        // A nameless status means no named result yet, so it is no baseline
        if (string.IsNullOrEmpty(previousStatus?.ClientName) && !string.IsNullOrEmpty(newStatus.ClientName))
        {
            previousStatus = null;
        }

        // Determine if there's a significant change
        bool isStateChange = previousStatus == null || 
                             previousStatus.IsHealthy != newStatus.IsHealthy;
        bool isDetailChange = previousStatus != null &&
                              (previousStatus.ErrorMessage != newStatus.ErrorMessage ||
                               previousStatus.ClientName != newStatus.ClientName);

        // Raise event if there's a significant change
        if (isStateChange || isDetailChange)
        {
            if (isStateChange)
            {
                _logger.LogInformation(
                    "Client {ClientId} health changed: {Status}", 
                    newStatus.ClientId, 
                    newStatus.IsHealthy ? "Healthy" : "Unhealthy");
            }
            
            OnClientHealthChanged(new ClientHealthChangedEventArgs(
                newStatus.ClientId, 
                newStatus, 
                previousStatus));
        }
    }
    
    private void OnClientHealthChanged(ClientHealthChangedEventArgs e)
    {
        ClientHealthChanged?.Invoke(this, e);
    }
}
