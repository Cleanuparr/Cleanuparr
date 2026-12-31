using System.Net.Http.Headers;
using Cleanuparr.Domain.Entities.HealthCheck;
using Cleanuparr.Infrastructure.Helpers;
using Cleanuparr.Infrastructure.Http;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Persistence.Models.Configuration;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using QBittorrent.Client;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;

public partial class QBitService : DownloadService, IOrphanClaimsCapable, IQueueCheckCapable, IFileBlockingCapable, IUnlinkedFilterCapable, ISeedingFilterCapable, IIgnoreSeedersCapable, IErrorRecoveryCapable, ITaggingCapable, IAltSpeedLimitCapable, IMetadataStallCapable, IFileListingCapable
{
    protected readonly IQBittorrentClientWrapper _client;
    private readonly IDryRunInterceptor _dryRunInterceptor;
    private bool? _altSpeedLimitActive;
    // qBittorrent answers a write for a torrent it no longer has with success.
    private bool _confirmTorrentExistence;

    public QBitService(
        ILogger<QBitService> logger,
        IDryRunInterceptor dryRunInterceptor,
        IDynamicHttpClientProvider httpClientProvider,
        DownloadClientConfig downloadClientConfig
    ) : base(logger, httpClientProvider, downloadClientConfig)
    {
        _dryRunInterceptor = dryRunInterceptor;
        if (!string.IsNullOrWhiteSpace(downloadClientConfig.ApiKey))
        {
            _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", downloadClientConfig.ApiKey);
        }

        var qBittorrentClient = new QBittorrentClient(_httpClient, downloadClientConfig.Url);
        _client = new QBittorrentClientWrapper(qBittorrentClient);
    }

    // Internal constructor for testing
    internal QBitService(
        ILogger<QBitService> logger,
        IDryRunInterceptor dryRunInterceptor,
        IDynamicHttpClientProvider httpClientProvider,
        DownloadClientConfig downloadClientConfig,
        IQBittorrentClientWrapper clientWrapper
    ) : base(logger, httpClientProvider, downloadClientConfig)
    {
        _dryRunInterceptor = dryRunInterceptor;
        _client = clientWrapper;
    }
    
    public override async Task LoginAsync()
    {
        if (!string.IsNullOrWhiteSpace(_downloadClientConfig.ApiKey))
        {
            _logger.LogDebug("API key configured for client {ClientId}, skipping login", _downloadClientConfig.Id);
            return;
        }

        if (string.IsNullOrEmpty(_downloadClientConfig.Username) && string.IsNullOrEmpty(_downloadClientConfig.Password))
        {
            _logger.LogDebug("No credentials configured for client {ClientId}, skipping login", _downloadClientConfig.Id);
            return;
        }

        try
        {
            await _client.LoginAsync(_downloadClientConfig.Username, _downloadClientConfig.Password);
            _logger.LogDebug("Successfully logged in to qBittorrent client {ClientId}", _downloadClientConfig.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to login to qBittorrent client {ClientId}", _downloadClientConfig.Id);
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

            if (!string.IsNullOrWhiteSpace(_downloadClientConfig.ApiKey))
            {
                // login with an API key returns 403, so probe an auth-protected endpoint
                await _client.GetAlternativeSpeedLimitsEnabledAsync();
                _logger.LogDebug("Health check: Successfully authenticated to qBittorrent client {ClientId}", _downloadClientConfig.Id);
            }
            else if (hasCredentials)
            {
                // Health requires a successful login when credentials are provided
                await _client.LoginAsync(_downloadClientConfig.Username, _downloadClientConfig.Password);
                _logger.LogDebug("Health check: Successfully logged in to qBittorrent client {ClientId}", _downloadClientConfig.Id);
            }
            else
            {
                // If no credentials, test connectivity using version endpoint
                await _client.GetApiVersionAsync();
                _logger.LogDebug("Health check: Successfully connected to qBittorrent client {ClientId}", _downloadClientConfig.Id);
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
            
            _logger.LogWarning(ex, "Health check failed for qBittorrent client {ClientId}", _downloadClientConfig.Id);
            
            return new HealthCheckResult
            {
                IsHealthy = false,
                ErrorMessage = $"Connection failed: {ex.Message}",
                ResponseTime = stopwatch.Elapsed
            };
        }
    }

    /// <summary>
    /// Syncs blacklist patterns from configured file to qBittorrent excluded file names
    /// </summary>
    /// <param name="excludedFileNames">List of excluded file names for qBittorrent</param>
    public async Task UpdateBlacklistAsync(string excludedFileNames)
    {
        Preferences preferences = new()
        {
            AdditionalData = new Dictionary<string, JToken>
            {
                { "excluded_file_names", excludedFileNames }
            }
        };

        await _client.SetPreferencesAsync(preferences);
    }
    
    /// <summary>
    /// Reads the real trackers of a torrent, dropping the "** [DHT] **" style pseudo-rows.
    /// </summary>
    /// <returns>
    /// An empty list for a trackerless torrent, or null when qBittorrent no longer knows the hash.
    /// </returns>
    private async Task<IReadOnlyList<TorrentTracker>?> GetTrackersAsync(string hash)
    {
        IReadOnlyList<TorrentTracker>? trackers = await _client.GetTorrentTrackersAsync(hash);

        return trackers
            ?.Where(x => x.Url?.Contains("**") is not true)
            .ToList();
    }

    /// <summary>
    /// Reads the private flag from the torrent list entry, falling back to the properties endpoint.
    /// </summary>
    /// <returns>The flag, or null when the properties request found no torrent.</returns>
    private async Task<bool?> GetIsPrivateAsync(TorrentInfo torrent)
    {
        // qBittorrent 5.0 and later include the flag in the torrent list once metadata is loaded.
        if (torrent.AdditionalData?.TryGetValue("private", out JToken? privateToken) is true &&
            privateToken is { Type: JTokenType.Boolean })
        {
            return privateToken.Value<bool>();
        }

        TorrentProperties? properties = await _client.GetTorrentPropertiesAsync(torrent.Hash);
        if (properties is null)
        {
            return null;
        }

        return properties.AdditionalData?.TryGetValue("is_private", out JToken? dictValue) is true &&
               bool.TryParse(dictValue?.ToString(), out bool boolValue) &&
               boolValue;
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
            _altSpeedLimitActive = await _client.GetAlternativeSpeedLimitsEnabledAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read alternate speed limits state from qBittorrent client {Name}", _downloadClientConfig.Name);
            throw;
        }

        return _altSpeedLimitActive.Value;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _client.Dispose();
        }

        base.Dispose(disposing);
    }
}