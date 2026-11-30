using Cleanuparr.Domain.Entities.HealthCheck;
using Cleanuparr.Infrastructure.Http;
using Cleanuparr.Persistence.Models.Configuration;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;

/// <summary>
/// µTorrent download service implementation
/// Provides business logic layer on top of UTorrentClient
/// </summary>
public partial class UTorrentService : DownloadService, IOrphanClaimsCapable, IQueueCheckCapable, IFileBlockingCapable, IUnlinkedCapable, IDeadTorrentCapable, IErrorRecoveryCapable, IFileListingCapable
{
    private readonly IUTorrentClientWrapper _client;
    private readonly TimeProvider _timeProvider;

    public UTorrentService(
        ILogger<UTorrentService> logger,
        IMemoryCache cache,
        IDynamicHttpClientProvider httpClientProvider,
        DownloadClientConfig downloadClientConfig,
        ILoggerFactory loggerFactory,
        TimeProvider timeProvider
    ) : base(logger, httpClientProvider, downloadClientConfig)
    {
        _timeProvider = timeProvider;
        // Create the new layered client with dependency injection
        var httpService = new UTorrentHttpService(_httpClient, downloadClientConfig, loggerFactory.CreateLogger<UTorrentHttpService>());
        var authenticator = new UTorrentAuthenticator(
            cache,
            httpService,
            downloadClientConfig,
            loggerFactory.CreateLogger<UTorrentAuthenticator>(),
            timeProvider
        );
        var responseParser = new UTorrentResponseParser(loggerFactory.CreateLogger<UTorrentResponseParser>());

        var client = new UTorrentClient(
            downloadClientConfig,
            authenticator,
            httpService,
            responseParser,
            loggerFactory.CreateLogger<UTorrentClient>()
        );
        _client = new UTorrentClientWrapper(client);
    }

    // Internal constructor for testing
    internal UTorrentService(
        ILogger<UTorrentService> logger,
        IDynamicHttpClientProvider httpClientProvider,
        DownloadClientConfig downloadClientConfig,
        TimeProvider timeProvider,
        IUTorrentClientWrapper clientWrapper
    ) : base(logger, httpClientProvider, downloadClientConfig)
    {
        _timeProvider = timeProvider;
        _client = clientWrapper;
    }

    /// <summary>
    /// Authenticates with µTorrent Web UI
    /// </summary>
    public override async Task LoginAsync()
    {
        try
        {
            var loginSuccess = await _client.LoginAsync();
            
            if (!loginSuccess)
            {
                throw new InvalidOperationException("Failed to authenticate with µTorrent Web UI");
            }
            
            _logger.LogDebug("Successfully logged in to µTorrent client {clientId}", _downloadClientConfig.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to login to µTorrent client {clientId}", _downloadClientConfig.Id);
            throw;
        }
    }

    /// <summary>
    /// Performs health check for µTorrent service
    /// </summary>
    public override async Task<HealthCheckResult> HealthCheckAsync()
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        
        try
        {
            // Test authentication and basic connectivity
            await _client.LoginAsync();
            
            // Test API connectivity with a simple request
            await _client.TestConnectionAsync();

            _logger.LogDebug("Health check: Successfully connected to µTorrent client {clientId}", _downloadClientConfig.Id);

            stopwatch.Stop();

            return new HealthCheckResult
            {
                IsHealthy = true,
                ResponseTime = stopwatch.Elapsed
            };
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            
            _logger.LogError(ex, "Health check failed for µTorrent client {clientId}", _downloadClientConfig.Id);

            return new HealthCheckResult
            {
                IsHealthy = false,
                ResponseTime = stopwatch.Elapsed,
                ErrorMessage = ex.Message
            };
        }
    }
} 