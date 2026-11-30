using Cleanuparr.Domain.Entities.HealthCheck;
using Cleanuparr.Infrastructure.Http;
using Cleanuparr.Persistence.Models.Configuration;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;

public partial class RTorrentService : DownloadService, IOrphanClaimsCapable, IQueueCheckCapable, IFileBlockingCapable, ISeedingCleanupCapable, IUnlinkedCapable, IFloodTagsCapable, IClientClaimedPathsCapable
{
    private readonly IRTorrentClientWrapper _client;
    private readonly TimeProvider _timeProvider;

    public RTorrentService(
        ILogger<RTorrentService> logger,
        IDynamicHttpClientProvider httpClientProvider,
        DownloadClientConfig downloadClientConfig,
        TimeProvider timeProvider
    ) : base(logger, httpClientProvider, downloadClientConfig)
    {
        _timeProvider = timeProvider;
        var rtorrentClient = new RTorrentClient(downloadClientConfig, _httpClient);
        _client = new RTorrentClientWrapper(rtorrentClient);
    }

    // Internal constructor for testing
    internal RTorrentService(
        ILogger<RTorrentService> logger,
        IDynamicHttpClientProvider httpClientProvider,
        DownloadClientConfig downloadClientConfig,
        TimeProvider timeProvider,
        IRTorrentClientWrapper clientWrapper
    ) : base(logger, httpClientProvider, downloadClientConfig)
    {
        _timeProvider = timeProvider;
        _client = clientWrapper;
    }

    /// <summary>
    /// rTorrent uses HTTP Basic Auth (typically via reverse proxy).
    /// Credentials are sent automatically with each request when configured.
    /// </summary>
    public override Task LoginAsync()
    {
        return Task.CompletedTask;
    }

    public override async Task<HealthCheckResult> HealthCheckAsync()
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            // Try to get the version - this is a simple health check
            var version = await _client.GetVersionAsync();

            stopwatch.Stop();

            _logger.LogDebug("Health check: rTorrent version {version} for client {clientId}", version, _downloadClientConfig.Id);

            return new HealthCheckResult
            {
                IsHealthy = true,
                ResponseTime = stopwatch.Elapsed
            };
        }
        catch (Exception ex)
        {
            stopwatch.Stop();

            _logger.LogWarning(ex, "Health check failed for rTorrent client {clientId}", _downloadClientConfig.Id);

            return new HealthCheckResult
            {
                IsHealthy = false,
                ErrorMessage = $"Connection failed: {ex.Message}",
                ResponseTime = stopwatch.Elapsed
            };
        }
    }
}
