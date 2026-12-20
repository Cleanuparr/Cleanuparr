using System.Text.RegularExpressions;
using Cleanuparr.Domain.Entities.Amule.Response;
using Cleanuparr.Domain.Entities.HealthCheck;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Events.Interfaces;
using Cleanuparr.Infrastructure.Features.Files;
using Cleanuparr.Infrastructure.Features.ItemStriker;
using Cleanuparr.Infrastructure.Features.MalwareBlocker;
using Cleanuparr.Infrastructure.Http;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Infrastructure.Services.Interfaces;
using Cleanuparr.Persistence.Models.Configuration;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.Amule;

public partial class AmuleService : TorrentDownloadService, IQueueCheckCapable, IFileBlockingCapable, IErrorRecoveryCapable, IFileListingCapable, IClientClaimedPathsCapable
{
    private static readonly Version MinimumVersion = new(3, 2, 0);

    private readonly IAmuleClientWrapper _client;

    public AmuleService(
        ILogger<AmuleService> logger,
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
        AmuleClient amuleClient = new(downloadClientConfig, _httpClient, timeProvider);
        _client = new AmuleClientWrapper(amuleClient);
    }

    internal AmuleService(
        ILogger<AmuleService> logger,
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
        IAmuleClientWrapper clientWrapper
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

    /// <summary>
    /// Finds the download an *arr id points at, in the queue or among the finished shared files, or null when aMule has neither.
    /// </summary>
    private async Task<AmuleItemWrapper?> FindDownloadAsync(string downloadId)
    {
        List<AmuleDownload> downloads = await GetDownloadListAsync();
        AmuleDownload? match = downloads.FirstOrDefault(x => AmuleDownloadIdMatcher.IsMatch(downloadId, x.Hash ?? string.Empty));

        if (match is not null)
        {
            List<AmuleCategory> categories = await GetCategoriesAsync();
            AmuleCategory? category = categories.FirstOrDefault(x => x.Index == match.CategoryIndex);

            return new AmuleItemWrapper(match, category?.Name ?? string.Empty, category?.SavePath ?? string.Empty, downloadId.ToLowerInvariant());
        }

        List<AmuleSharedFile>? shared = await _client.GetSharedAsync();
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
            ResolveCategoryName(detail.Directory, await GetCategoriesAsync()),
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
