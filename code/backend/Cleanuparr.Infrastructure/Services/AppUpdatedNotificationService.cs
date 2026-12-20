using Cleanuparr.Infrastructure.Features.Notifications;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration.General;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Services;

/// <summary>
/// Sends the app updated notification once at startup when the version differs from the previous run.
/// </summary>
public sealed class AppUpdatedNotificationService : BackgroundService
{
    private const string DevVersion = "v0.0.0";

    private readonly ILogger<AppUpdatedNotificationService> _logger;
    private readonly AppStatusSnapshot _snapshot;
    private readonly IServiceScopeFactory _scopeFactory;

    public AppUpdatedNotificationService(
        ILogger<AppUpdatedNotificationService> logger,
        AppStatusSnapshot snapshot,
        IServiceScopeFactory scopeFactory
    )
    {
        _logger = logger;
        _snapshot = snapshot;
        _scopeFactory = scopeFactory;
    }

    protected override async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        string? currentVersion = _snapshot.Current.CurrentVersion;

        if (string.IsNullOrEmpty(currentVersion) || currentVersion == DevVersion)
        {
            return;
        }

        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            await using DataContext dataContext = scope.ServiceProvider.GetRequiredService<DataContext>();

            GeneralConfig config = await dataContext.GeneralConfigs.FirstAsync(cancellationToken);
            string? previousVersion = config.LastRunVersion;

            if (previousVersion == currentVersion)
            {
                return;
            }

            if (previousVersion is not null)
            {
                INotificationPublisher publisher = scope.ServiceProvider.GetRequiredService<INotificationPublisher>();
                await publisher.NotifyAppUpdated(previousVersion, currentVersion);
            }

            config.LastRunVersion = currentVersion;
            await dataContext.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to check for an app update since the last run");
        }
    }
}
