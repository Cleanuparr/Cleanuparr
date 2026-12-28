using System.Text.RegularExpressions;
using Cleanuparr.Domain.Entities.Amule.Response;
using Cleanuparr.Domain.Entities.HealthCheck;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Http;
using Cleanuparr.Persistence.Models.Configuration;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.Amule;

public partial class AmuleService : DownloadService, IOrphanClaimsCapable, IQueueCheckCapable, IFileBlockingCapable, ISeedingCleanupCapable, IErrorRecoveryCapable, IFileListingCapable, IClientClaimedPathsCapable
{
    private static readonly Version MinimumVersion = new(3, 2, 0);
    private static readonly TimeSpan ListLifetime = TimeSpan.FromSeconds(10);

    private readonly IAmuleClientWrapper _client;
    private readonly TimeProvider _timeProvider;
    private List<AmuleDownload>? _downloads;
    private DateTimeOffset? _downloadsLoadedAt;
    private List<AmuleCategory>? _categories;
    private DateTimeOffset? _categoriesLoadedAt;
    private List<AmuleSharedFile>? _sharedFiles;
    private DateTimeOffset? _sharedFilesLoadedAt;

    public AmuleService(
        ILogger<AmuleService> logger,
        IDynamicHttpClientProvider httpClientProvider,
        DownloadClientConfig downloadClientConfig,
        TimeProvider timeProvider
    ) : base(logger, httpClientProvider, downloadClientConfig)
    {
        _timeProvider = timeProvider;
        AmuleClient amuleClient = new(downloadClientConfig, _httpClient, timeProvider);
        _client = new AmuleClientWrapper(amuleClient);
    }

    internal AmuleService(
        ILogger<AmuleService> logger,
        IDynamicHttpClientProvider httpClientProvider,
        DownloadClientConfig downloadClientConfig,
        TimeProvider timeProvider,
        IAmuleClientWrapper clientWrapper
    ) : base(logger, httpClientProvider, downloadClientConfig)
    {
        _timeProvider = timeProvider;
        _client = clientWrapper;
    }

    public override async Task LoginAsync()
    {
        try
        {
            await EnsureDaemonReadyAsync();
            await _client.LoginAsync();

            _logger.LogDebug("Successfully logged in to aMule client {ClientId}", _downloadClientConfig.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to login to aMule client {ClientId}", _downloadClientConfig.Id);
            throw;
        }
    }

    public override async Task<HealthCheckResult> HealthCheckAsync()
    {
        System.Diagnostics.Stopwatch stopwatch = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            await EnsureDaemonReadyAsync();
            await _client.LoginAsync();

            _logger.LogDebug("Health check: Successfully logged in to aMule client {ClientId}", _downloadClientConfig.Id);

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

            _logger.LogWarning(ex, "Health check failed for aMule client {ClientId}", _downloadClientConfig.Id);

            return new HealthCheckResult
            {
                IsHealthy = false,
                ErrorMessage = $"Connection failed: {ex.Message}",
                ResponseTime = stopwatch.Elapsed
            };
        }
    }

    /// <summary>
    /// amuleapi answers while amuled is unreachable or still loading, so the health call decides whether the daemon is usable.
    /// </summary>
    private async Task EnsureDaemonReadyAsync()
    {
        AmuleHealthResponse? health = await _client.GetHealthAsync();

        if (health is null)
        {
            throw new AmuleClientException("aMule returned no health status");
        }

        if (!health.EcConnected)
        {
            throw new AmuleClientException("amuleapi is not connected to the aMule daemon");
        }

        if (!health.SnapshotReady)
        {
            throw new AmuleClientException("amuleapi has not loaded the aMule state yet");
        }

        // 3.1.0 lacks shared-file deletion and the incomplete flag on list rows.
        string? versionText = (await _client.GetVersionAsync())?.AmuleapiVersion;
        Match match = LeadingVersionRegex().Match(versionText ?? string.Empty);

        if (match.Success
            && Version.TryParse(match.Value, out Version? version)
            && new Version(version.Major, version.Minor, Math.Max(version.Build, 0)) < MinimumVersion)
        {
            throw new AmuleClientException($"amuleapi {versionText} is not supported, {MinimumVersion} or newer is required");
        }
    }

    [GeneratedRegex(@"^\d+\.\d+(\.\d+)?")]
    private static partial Regex LeadingVersionRegex();

    private async Task<List<AmuleCategory>> GetCategoriesAsync() =>
        await _client.GetCategoriesAsync() ?? [];

    private async Task<List<AmuleDownload>> GetDownloadListAsync() =>
        await _client.GetDownloadsAsync() ?? throw new AmuleClientException("aMule returned no download list");

    private async Task<List<AmuleDownload>> GetCachedDownloadListAsync()
    {
        if (_downloads is not null
            && _downloadsLoadedAt is DateTimeOffset loadedAt
            && _timeProvider.GetUtcNow() - loadedAt < ListLifetime)
        {
            return _downloads;
        }

        List<AmuleDownload> downloads = await GetDownloadListAsync();
        _downloads = downloads;
        _downloadsLoadedAt = _timeProvider.GetUtcNow();
        return downloads;
    }

    private async Task<List<AmuleCategory>> GetCachedCategoriesAsync()
    {
        if (_categories is not null
            && _categoriesLoadedAt is DateTimeOffset loadedAt
            && _timeProvider.GetUtcNow() - loadedAt < ListLifetime)
        {
            return _categories;
        }

        List<AmuleCategory>? categories = await _client.GetCategoriesAsync();
        if (categories is null)
        {
            return [];
        }

        _categories = categories;
        _categoriesLoadedAt = _timeProvider.GetUtcNow();
        return categories;
    }

    private async Task<List<AmuleSharedFile>?> GetCachedSharedFilesAsync()
    {
        if (_sharedFiles is not null
            && _sharedFilesLoadedAt is DateTimeOffset loadedAt
            && _timeProvider.GetUtcNow() - loadedAt < ListLifetime)
        {
            return _sharedFiles;
        }

        List<AmuleSharedFile>? shared = await _client.GetSharedAsync();
        if (shared is null)
        {
            return null;
        }

        _sharedFiles = shared;
        _sharedFilesLoadedAt = _timeProvider.GetUtcNow();
        return shared;
    }

    private void ClearLists()
    {
        _downloads = null;
        _downloadsLoadedAt = null;
        _categories = null;
        _categoriesLoadedAt = null;
        _sharedFiles = null;
        _sharedFilesLoadedAt = null;
    }

    /// <summary>
    /// Finds the download an *arr id points at, in the queue or among the finished shared files, or null when aMule has neither.
    /// </summary>
    private async Task<AmuleItemWrapper?> FindDownloadAsync(string downloadId)
    {
        List<AmuleDownload> downloads = await GetCachedDownloadListAsync();
        AmuleDownload? match = downloads.FirstOrDefault(x => AmuleDownloadIdMatcher.IsMatch(downloadId, x.Hash ?? string.Empty));

        if (match is not null)
        {
            List<AmuleCategory> categories = await GetCachedCategoriesAsync();
            AmuleCategory? category = categories.FirstOrDefault(x => x.Index == match.CategoryIndex);

            return new AmuleItemWrapper(match, category?.Name ?? string.Empty, category?.SavePath ?? string.Empty, downloadId.ToLowerInvariant());
        }

        List<AmuleSharedFile>? shared = await GetCachedSharedFilesAsync();
        AmuleSharedFile? finished = shared?.FirstOrDefault(x => !x.Incomplete && AmuleDownloadIdMatcher.IsMatch(downloadId, x.Hash ?? string.Empty));

        if (finished is null)
        {
            return null;
        }

        AmuleSharedFileDetail? detail = await _client.GetSharedFileAsync(finished.Hash!);

        if (detail is null)
        {
            return null;
        }

        return new AmuleItemWrapper(
            detail,
            ResolveCategoryName(detail.Directory, await GetCachedCategoriesAsync()),
            _timeProvider.GetUtcNow(),
            downloadId.ToLowerInvariant());
    }

    /// <summary>
    /// A finished file sits in the directory of its category. The lowest index wins when several categories share a directory.
    /// </summary>
    private static string ResolveCategoryName(string? directory, IReadOnlyList<AmuleCategory> categories)
    {
        if (string.IsNullOrEmpty(directory))
        {
            return string.Empty;
        }

        string trimmedDirectory = TrimTrailingSeparator(directory);

        return categories
            .OrderBy(x => x.Index)
            .FirstOrDefault(x => !string.IsNullOrEmpty(x.SavePath) && TrimTrailingSeparator(x.SavePath) == trimmedDirectory)
            ?.Name ?? string.Empty;
    }

    private static string TrimTrailingSeparator(string path) => path.TrimEnd('/', '\\');
}
