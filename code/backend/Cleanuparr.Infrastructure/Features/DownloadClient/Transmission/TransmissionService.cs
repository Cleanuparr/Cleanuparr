using Cleanuparr.Domain.Entities.HealthCheck;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Events;
using Cleanuparr.Infrastructure.Events.Interfaces;
using Cleanuparr.Infrastructure.Features.Files;
using Cleanuparr.Infrastructure.Features.ItemStriker;
using Cleanuparr.Infrastructure.Features.MalwareBlocker;
using Cleanuparr.Infrastructure.Http;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Infrastructure.Services;
using Cleanuparr.Infrastructure.Services.Interfaces;
using Cleanuparr.Persistence.Models.Configuration;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Transmission.API.RPC;
using Transmission.API.RPC.Entity;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.Transmission;

public partial class TransmissionService : TorrentDownloadService, IQueueCheckCapable, IFileBlockingCapable, IUnlinkedCapable, IUnlinkedFilterCapable, IDeadTorrentCapable, IErrorRecoveryCapable, ITaggingCapable, IAltSpeedLimitCapable, IFileListingCapable
{
    private readonly ITransmissionClientWrapper _client;
    private bool? _altSpeedLimitActive;

    private static readonly string[] Fields =
    [
        TorrentFields.FILES,
        TorrentFields.FILE_STATS,
        TorrentFields.HASH_STRING,
        TorrentFields.ID,
        TorrentFields.ETA,
        TorrentFields.NAME,
        TorrentFields.STATUS,
        TorrentFields.IS_PRIVATE,
        TorrentFields.DOWNLOADED_EVER,
        TorrentFields.DOWNLOAD_DIR,
        TorrentFields.SECONDS_SEEDING,
        TorrentFields.TRACKER_STATS,
        TorrentFields.UPLOAD_RATIO,
        TorrentFields.TRACKERS,
        TorrentFields.RATE_DOWNLOAD,
        TorrentFields.TOTAL_SIZE,
        TorrentFields.LABELS,
        TorrentFields.IS_FINISHED,
        TorrentFields.ADDED_DATE,
        TorrentFields.ERROR,
        TorrentFields.ERROR_STRING,
    ];

    public TransmissionService(
        ILogger<TransmissionService> logger,
        IFilenameEvaluator filenameEvaluator,
        IStriker striker,
        IDryRunInterceptor dryRunInterceptor,
        IHardLinkFileService hardLinkFileService,
        IDynamicHttpClientProvider httpClientProvider,
        IEventPublisher eventPublisher,
        IBlocklistProvider blocklistProvider,
        DownloadClientConfig downloadClientConfig,
        IQueueRuleEvaluator queueRuleEvaluator,
        ISeedingRuleEvaluator seedingRuleEvaluator,
        TimeProvider timeProvider
    ) : base(
        logger,
        filenameEvaluator, striker, dryRunInterceptor, hardLinkFileService,
        httpClientProvider, eventPublisher, blocklistProvider, downloadClientConfig, queueRuleEvaluator, seedingRuleEvaluator, timeProvider
    )
    {
        UriBuilder uriBuilder = new(_downloadClientConfig.Url);
        uriBuilder.Path = $"{uriBuilder.Path.TrimEnd('/')}/rpc";

        // In Digest mode the handler's CredentialCache answers instead.
        bool useBasicAuth = _downloadClientConfig.HttpAuthType == HttpAuthType.Basic;
        var client = new Client(
            _httpClient,
            uriBuilder.Uri.ToString(),
            login: useBasicAuth ? _downloadClientConfig.Username : null,
            password: useBasicAuth ? _downloadClientConfig.Password : null
        );
        _client = new TransmissionClientWrapper(client);
    }

    // Internal constructor for testing
    internal TransmissionService(
        ILogger<TransmissionService> logger,
        IFilenameEvaluator filenameEvaluator,
        IStriker striker,
        IDryRunInterceptor dryRunInterceptor,
        IHardLinkFileService hardLinkFileService,
        IDynamicHttpClientProvider httpClientProvider,
        IEventPublisher eventPublisher,
        IBlocklistProvider blocklistProvider,
        DownloadClientConfig downloadClientConfig,
        IQueueRuleEvaluator queueRuleEvaluator,
        ISeedingRuleEvaluator seedingRuleEvaluator,
         TimeProvider timeProvider,
        ITransmissionClientWrapper clientWrapper
    ) : base(
        logger,
        filenameEvaluator, striker, dryRunInterceptor, hardLinkFileService,
        httpClientProvider, eventPublisher, blocklistProvider, downloadClientConfig, queueRuleEvaluator, seedingRuleEvaluator, timeProvider
    )
    {
        _client = clientWrapper;
    }

    public override async Task LoginAsync()
    {
        try 
        {
            await _client.GetSessionInformationAsync();
            _logger.LogDebug("Successfully logged in to Transmission client {clientId}", _downloadClientConfig.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to login to Transmission client {clientId}", _downloadClientConfig.Id);
            throw;
        }
    }

    public override async Task<HealthCheckResult> HealthCheckAsync()
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        
        try
        {
            bool hasCredentials = !string.IsNullOrEmpty(_downloadClientConfig.Username) || 
                                  !string.IsNullOrEmpty(_downloadClientConfig.Password);

            if (hasCredentials)
            {
                // If credentials are provided, we must be able to authenticate for the service to be healthy
                await _client.GetSessionInformationAsync();
                _logger.LogDebug("Health check: Successfully authenticated with Transmission client {clientId}", _downloadClientConfig.Id);
            }
            else
            {
                // If no credentials, test basic connectivity with a simple RPC call
                // This will likely fail with authentication error, but that tells us the service is running
                try
                {
                    await _client.GetSessionInformationAsync();
                    _logger.LogDebug("Health check: Successfully connected to Transmission client {clientId}", _downloadClientConfig.Id);
                }
                catch (Exception ex) when (ex.Message.Contains("401") || ex.Message.Contains("Unauthorized"))
                {
                    // Authentication error means the service is running but requires credentials
                    _logger.LogDebug("Health check: Transmission client {clientId} is running but requires authentication", _downloadClientConfig.Id);
                }
            }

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
            
            // Check if this is an authentication error when no credentials are provided
            bool isAuthError = ex.Message.Contains("401") || ex.Message.Contains("Unauthorized");
            bool hasCredentials = !string.IsNullOrEmpty(_downloadClientConfig.Username) || 
                                  !string.IsNullOrEmpty(_downloadClientConfig.Password);
            
            if (isAuthError && !hasCredentials)
            {
                // Authentication error without credentials means service is running
                return new HealthCheckResult
                {
                    IsHealthy = true,
                    ResponseTime = stopwatch.Elapsed
                };
            }
            
            _logger.LogWarning(ex, "Health check failed for Transmission client {clientId}", _downloadClientConfig.Id);
            
            return new HealthCheckResult
            {
                IsHealthy = false,
                ErrorMessage = $"Connection failed: {ex.Message}",
                ResponseTime = stopwatch.Elapsed
            };
        }
    }
    
    /// <inheritdoc/>
    public async Task<bool> IsAltSpeedLimitActiveAsync()
    {
        if (_altSpeedLimitActive is not null)
        {
            return _altSpeedLimitActive.Value;
        }

        try
        {
            SessionInfo? session = await _client.GetSessionInformationAsync();
            _altSpeedLimitActive = session?.AlternativeSpeedEnabled is true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read alternate speed state from Transmission client {name}", _downloadClientConfig.Name);
            throw;
        }

        return _altSpeedLimitActive.Value;
    }

    private async Task<TorrentInfo?> GetTorrentAsync(string hash)
    {
        return (await _client.TorrentGetAsync(Fields, hash))
            ?.Torrents
            ?.FirstOrDefault();
    }
}
