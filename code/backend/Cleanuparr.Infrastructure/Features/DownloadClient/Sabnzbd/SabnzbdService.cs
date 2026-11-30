using Cleanuparr.Domain.Entities.HealthCheck;
using Cleanuparr.Infrastructure.Http;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Persistence.Models.Configuration;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.Sabnzbd;

public partial class SabnzbdService : DownloadService, IOrphanClaimsCapable, IQueueCheckCapable, IFileBlockingCapable, IClientClaimedPathsCapable
{
    private readonly ISabnzbdClientWrapper _client;
    private readonly IDryRunInterceptor _dryRunInterceptor;

    public SabnzbdService(
        ILogger<SabnzbdService> logger,
        IDryRunInterceptor dryRunInterceptor,
        IDynamicHttpClientProvider httpClientProvider,
        DownloadClientConfig downloadClientConfig
    ) : base(logger, httpClientProvider, downloadClientConfig)
    {
        _dryRunInterceptor = dryRunInterceptor;
        var sabnzbdClient = new SabnzbdClient(downloadClientConfig, _httpClient);
        _client = new SabnzbdClientWrapper(sabnzbdClient);
    }

    // Internal constructor for testing
    internal SabnzbdService(
        ILogger<SabnzbdService> logger,
        IDryRunInterceptor dryRunInterceptor,
        IDynamicHttpClientProvider httpClientProvider,
        DownloadClientConfig downloadClientConfig,
        ISabnzbdClientWrapper clientWrapper
    ) : base(logger, httpClientProvider, downloadClientConfig)
    {
        _dryRunInterceptor = dryRunInterceptor;
        _client = clientWrapper;
    }

    public override async Task LoginAsync()
    {
        try
        {
            await _client.ValidateApiKeyAsync();
            _logger.LogDebug("Successfully connected to SABnzbd client {ClientId}", _downloadClientConfig.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to connect to SABnzbd client {ClientId}", _downloadClientConfig.Id);
            throw;
        }
    }

    public override async Task<HealthCheckResult> HealthCheckAsync()
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            await _client.ValidateApiKeyAsync();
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

            _logger.LogWarning(ex, "Health check failed for SABnzbd client {ClientId}", _downloadClientConfig.Id);

            return new HealthCheckResult
            {
                IsHealthy = false,
                ErrorMessage = $"Connection failed: {ex.Message}",
                ResponseTime = stopwatch.Elapsed
            };
        }
    }
}
