using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Helpers;
using Cleanuparr.Infrastructure.Events.Interfaces;
using Cleanuparr.Infrastructure.Extensions;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.Files;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Infrastructure.Services.Interfaces;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;

/// <inheritdoc cref="ISeedingRulesCleanupService" />
public sealed class SeedingRulesCleanupService : ISeedingRulesCleanupService
{
    private readonly ILogger<SeedingRulesCleanupService> _logger;
    private readonly DataContext _dataContext;
    private readonly ISeedingRuleEvaluator _seedingRuleEvaluator;
    private readonly IDryRunInterceptor _dryRunInterceptor;
    private readonly IEventPublisher _eventPublisher;
    private readonly TimeProvider _timeProvider;
    private readonly IHardLinkScanner _hardLinkScanner;
    private readonly IHardLinkFileService _hardLinkFileService;

    public SeedingRulesCleanupService(
        ILogger<SeedingRulesCleanupService> logger,
        DataContext dataContext,
        ISeedingRuleEvaluator seedingRuleEvaluator,
        IDryRunInterceptor dryRunInterceptor,
        IEventPublisher eventPublisher,
        TimeProvider timeProvider,
        IHardLinkScanner hardLinkScanner,
        IHardLinkFileService hardLinkFileService)
    {
        _logger = logger;
        _dataContext = dataContext;
        _seedingRuleEvaluator = seedingRuleEvaluator;
        _dryRunInterceptor = dryRunInterceptor;
        _eventPublisher = eventPublisher;
        _timeProvider = timeProvider;
        _hardLinkScanner = hardLinkScanner;
        _hardLinkFileService = hardLinkFileService;
    }

    public async Task CleanAsync(ISeedingCleanupCapable downloadService, List<ITorrentItemWrapper> clientDownloads, CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            DownloadClientConfig config = downloadService.ClientConfig;
            List<ISeedingRule> seedingRules = config.TypeName switch
            {
                DownloadClientTypeName.qBittorrent => (await _dataContext.QBitSeedingRules
                    .Where(r => r.DownloadClientConfigId == config.Id).AsNoTracking().ToListAsync()).Cast<ISeedingRule>().ToList(),
                DownloadClientTypeName.Deluge => (await _dataContext.DelugeSeedingRules
                    .Where(r => r.DownloadClientConfigId == config.Id).AsNoTracking().ToListAsync()).Cast<ISeedingRule>().ToList(),
                DownloadClientTypeName.Transmission => (await _dataContext.TransmissionSeedingRules
                    .Where(r => r.DownloadClientConfigId == config.Id).AsNoTracking().ToListAsync()).Cast<ISeedingRule>().ToList(),
                DownloadClientTypeName.uTorrent => (await _dataContext.UTorrentSeedingRules
                    .Where(r => r.DownloadClientConfigId == config.Id).AsNoTracking().ToListAsync()).Cast<ISeedingRule>().ToList(),
                DownloadClientTypeName.rTorrent => (await _dataContext.RTorrentSeedingRules
                    .Where(r => r.DownloadClientConfigId == config.Id).AsNoTracking().ToListAsync()).Cast<ISeedingRule>().ToList(),
                DownloadClientTypeName.Amule => (await _dataContext.AmuleSeedingRules
                    .Where(r => r.DownloadClientConfigId == config.Id).AsNoTracking().ToListAsync()).Cast<ISeedingRule>().ToList(),
                _ => []
            };

            if (seedingRules.Count is 0)
            {
                _logger.LogDebug("No seeding rules found for {clientName}", downloadService.ClientConfig.Name);
                return;
            }
            
            List<ITorrentItemWrapper>? downloadsToClean = downloadService is ISeedingFilterCapable filterCapable
                ? filterCapable.FilterDownloadsToBeCleaned(clientDownloads, seedingRules)
                : FilterDownloadsToBeCleaned(clientDownloads, seedingRules);

            if (downloadsToClean?.Count is null or 0)
            {
                return;
            }

            _logger.LogInformation("Evaluating {count} downloads for cleanup", downloadsToClean.Count);

            UnlinkedConfig? recheckConfig = await GetRecheckConfigAsync(downloadService);
            Lazy<bool> ignoredRootsReady = new(() => recheckConfig is not null && TryPopulateFileCounts(recheckConfig));

            await CleanDownloadsAsync(downloadService, downloadsToClean, seedingRules, recheckConfig, ignoredRootsReady, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to clean downloads for {clientName}", downloadService.ClientConfig.Name);
        }

        _logger.LogInformation("Finished cleanup evaluation");
    }

    private static List<ITorrentItemWrapper> FilterDownloadsToBeCleaned(List<ITorrentItemWrapper> downloads, List<ISeedingRule> seedingRules) =>
        downloads
            .Where(x => seedingRules.Any(rule => rule.Categories.Any(cat => x.MatchesCategory(cat))))
            .ToList();

    private async Task<UnlinkedConfig?> GetRecheckConfigAsync(ISeedingCleanupCapable downloadService)
    {
        if (downloadService is not IUnlinkedCapable)
        {
            return null;
        }

        UnlinkedConfig? unlinkedConfig = await _dataContext.UnlinkedConfigs
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.DownloadClientConfigId == downloadService.ClientConfig.Id);

        if (unlinkedConfig is not { Enabled: true, RecheckHardLinksBeforeCleanup: true })
        {
            return null;
        }

        return unlinkedConfig;
    }

    private bool TryPopulateFileCounts(UnlinkedConfig config)
    {
        try
        {
            _hardLinkFileService.PopulateFileCounts(config.IgnoredRootDirs);
            return true;
        }
        catch (Exception)
        {
            // The file service already logged the failing directory.
            return false;
        }
    }

    private async Task<bool> HasHardLinksAgainOrUnreadableAsync(
        ISeedingCleanupCapable downloadService,
        ITorrentItemWrapper torrent,
        UnlinkedConfig? recheckConfig,
        Lazy<bool> ignoredRootsReady,
        CancellationToken cancellationToken)
    {
        if (recheckConfig is null || downloadService is not IUnlinkedCapable unlinkedCapable)
        {
            return false;
        }

        bool isMarked = torrent.MatchesCategory(recheckConfig.TargetCategory)
            || torrent.Tags.Contains(recheckConfig.TargetCategory, StringComparer.OrdinalIgnoreCase);

        if (!isMarked)
        {
            return false;
        }

        if (recheckConfig.IgnoredRootDirs.Count > 0 && !ignoredRootsReady.Value)
        {
            _logger.LogWarning("skip | hardlinks could not be checked | {Name}", torrent.Name);
            return true;
        }

        (bool hasHardlinks, bool hasErrors) = await _hardLinkScanner.ScanForHardLinksAsync(
            unlinkedCapable,
            torrent,
            recheckConfig.IgnoredRootDirs.Count > 0,
            cancellationToken);

        if (hasErrors)
        {
            _logger.LogWarning("skip | hardlinks could not be checked | {Name}", torrent.Name);
            return true;
        }

        if (hasHardlinks)
        {
            _logger.LogInformation("skip | download has hardlinks again | {Name}", torrent.Name);
            return true;
        }

        return false;
    }

    private async Task CleanDownloadsAsync(
        ISeedingCleanupCapable downloadService,
        List<ITorrentItemWrapper> downloads,
        List<ISeedingRule> seedingRules,
        UnlinkedConfig? recheckConfig,
        Lazy<bool> ignoredRootsReady,
        CancellationToken cancellationToken)
    {
        foreach (ITorrentItemWrapper torrent in downloads)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrEmpty(torrent.DownloadId))
            {
                continue;
            }

            ISeedingRule? seedingRule = _seedingRuleEvaluator.GetMatchingRule(torrent, seedingRules);

            if (seedingRule is null)
            {
                _logger.LogTrace("No seeding rules matched | {Name}", torrent.Name);
                continue;
            }

            _logger.LogTrace("Seeding rule matched | {SeedingRule} | {Name}", seedingRule.Name, torrent.Name);

            if (seedingRule.Action is SeedingRuleAction.Unknown)
            {
                _logger.LogWarning(
                    "Skipping seeding rule with an action this version does not know | {SeedingRule} | {Name}",
                    seedingRule.Name,
                    torrent.Name
                );
                continue;
            }

            if (seedingRule.Action is SeedingRuleAction.Stop && torrent.IsStopped)
            {
                continue;
            }

            ContextProvider.Set(ContextProvider.Keys.ItemName, torrent.Name);
            ContextProvider.Set(ContextProvider.Keys.Hash, torrent.DownloadId);
            ContextProvider.SetDownloadClient(downloadService.ClientConfig);

            TimeSpan seedingTime = TimeSpan.FromSeconds(torrent.SeedingTimeSeconds);
            SeedingCheckResult result = ShouldCleanDownload(torrent.Ratio, seedingTime, torrent.SeederCount, torrent.LastActivityTime, seedingRule);

            if (!result.ShouldClean)
            {
                continue;
            }

            if (await HasHardLinksAgainOrUnreadableAsync(downloadService, torrent, recheckConfig, ignoredRootsReady, cancellationToken))
            {
                continue;
            }

            bool stopping = seedingRule.Action is SeedingRuleAction.Stop;

            try
            {
                await _dryRunInterceptor.InterceptAsync(() => stopping
                    ? downloadService.StopDownload(torrent)
                    : downloadService.DeleteDownload(torrent, seedingRule.DeleteSourceFiles));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                // The download stays in the client. The run continues with the next download.
                _logger.LogError(exception, "failed to clean download | {Name}", torrent.Name);
                continue;
            }

            string reason = result.Reason is CleanReason.MaxRatioReached
                ? "MAX_RATIO & MIN_SEED_TIME"
                : "MAX_SEED_TIME";

            if (stopping)
            {
                _logger.LogInformation("download stopped | {Reason} reached | {Name}", reason, torrent.Name);

                await _eventPublisher.PublishDownloadStopped(FiniteNumber.OrZero(torrent.Ratio), seedingTime, torrent.Category ?? string.Empty, result.Reason);
                continue;
            }

            _logger.LogInformation(
                "download cleaned | {Reason} reached | delete files: {DeleteFiles} | {Name}",
                reason,
                seedingRule.DeleteSourceFiles,
                torrent.Name
            );

            await _eventPublisher.PublishDownloadCleaned(FiniteNumber.OrZero(torrent.Ratio), seedingTime, torrent.Category ?? string.Empty, result.Reason);
        }
    }

    private SeedingCheckResult ShouldCleanDownload(double ratio, TimeSpan seedingTime, int? seederCount, DateTime? lastActivity, ISeedingRule seedingRule)
    {
        if (BelowMinimumSeeders(seederCount, seedingRule))
        {
            return new();
        }

        if (StillActiveWithinWindow(lastActivity, seedingRule))
        {
            return new();
        }

        // check ratio
        if (DownloadReachedRatio(ratio, seedingTime, seedingRule))
        {
            return new()
            {
                ShouldClean = true,
                Reason = CleanReason.MaxRatioReached
            };
        }

        // check max seed time
        if (DownloadReachedMaxSeedTime(seedingTime, seedingRule))
        {
            return new()
            {
                ShouldClean = true,
                Reason = CleanReason.MaxSeedTimeReached
            };
        }

        return new();
    }

    private bool DownloadReachedRatio(double ratio, TimeSpan seedingTime, ISeedingRule seedingRule)
    {
        if (!double.IsFinite(ratio) || !double.IsFinite(seedingRule.MaxRatio) || seedingRule.MaxRatio < 0)
        {
            return false;
        }

        if (!double.IsFinite(seedingRule.MinSeedTime))
        {
            return false;
        }

        string downloadName = ContextProvider.Get<string>(ContextProvider.Keys.ItemName);

        if (seedingRule.MinSeedTime > 0)
        {
            TimeSpan minSeedingTime = TimeSpan.FromHours(seedingRule.MinSeedTime);

            if (seedingTime < minSeedingTime)
            {
                _logger.LogDebug("skip | download has not reached MIN_SEED_TIME | {Name}", downloadName);
                return false;
            }
        }

        if (ratio < seedingRule.MaxRatio)
        {
            _logger.LogDebug("skip | download has not reached MAX_RATIO | {Name}", downloadName);
            return false;
        }

        // max ratio is 0 or reached
        return true;
    }

    private bool BelowMinimumSeeders(int? seederCount, ISeedingRule seedingRule)
    {
        if (seedingRule is not ISeedersFilterable { MinSeeders: > 0 } seedersFilterable)
        {
            return false;
        }

        string downloadName = ContextProvider.Get<string>(ContextProvider.Keys.ItemName);

        if (!seederCount.HasValue)
        {
            _logger.LogDebug("skip | download seeder count is unavailable | {Name}", downloadName);
            return true;
        }

        if (seederCount.Value >= seedersFilterable.MinSeeders)
        {
            return false;
        }

        _logger.LogDebug(
            "skip | download has fewer seeders than minimum | {Seeders}/{MinSeeders} | {Name}",
            seederCount.Value,
            seedersFilterable.MinSeeders,
            downloadName);
        return true;

    }

    private bool StillActiveWithinWindow(DateTime? lastActivity, ISeedingRule seedingRule)
    {
        if (seedingRule is not IInactivityFilterable { MaxInactiveDays: >= 0 } inactivityRule)
        {
            return false;
        }

        string downloadName = ContextProvider.Get<string>(ContextProvider.Keys.ItemName);

        if (lastActivity is null || lastActivity <= DateTime.UnixEpoch)
        {
            _logger.LogDebug("skip | download last activity is unavailable | {Name}", downloadName);
            return true;
        }

        double inactiveDays = (_timeProvider.GetUtcNow().UtcDateTime - lastActivity.Value).TotalDays;

        if (inactiveDays < inactivityRule.MaxInactiveDays)
        {
            _logger.LogDebug("skip | download still active within MAX_INACTIVE_DAYS | {Name}", downloadName);
            return true;
        }

        return false;
    }

    private bool DownloadReachedMaxSeedTime(TimeSpan seedingTime, ISeedingRule seedingRule)
    {
        if (!double.IsFinite(seedingRule.MaxSeedTime) || seedingRule.MaxSeedTime < 0)
        {
            return false;
        }

        string downloadName = ContextProvider.Get<string>(ContextProvider.Keys.ItemName);
        TimeSpan maxSeedingTime = TimeSpan.FromHours(seedingRule.MaxSeedTime);

        if (seedingRule.MaxSeedTime > 0 && seedingTime < maxSeedingTime)
        {
            _logger.LogDebug("skip | download has not reached MAX_SEED_TIME | {Name}", downloadName);
            return false;
        }

        // max seed time is 0 or reached
        return true;
    }
}
