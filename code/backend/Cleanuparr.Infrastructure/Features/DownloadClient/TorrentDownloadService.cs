using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Events.Interfaces;
using Cleanuparr.Infrastructure.Extensions;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.Files;
using Cleanuparr.Infrastructure.Features.ItemStriker;
using Cleanuparr.Infrastructure.Features.MalwareBlocker;
using Cleanuparr.Infrastructure.Http;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Infrastructure.Services.Interfaces;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Cleanuparr.Persistence.Models.Configuration.QueueCleaner;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// Base for the torrent clients: everything that only makes sense for downloads that seed
/// (slow/stall rules, seeding-rule cleanup, tags).
/// </summary>
public abstract class TorrentDownloadService : DownloadService, ISeedingCleanupCapable
{
    protected readonly IStriker _striker;
    protected readonly IHardLinkFileService _hardLinkFileService;
    protected readonly IQueueRuleEvaluator _queueRuleEvaluator;

    protected TorrentDownloadService(
        ILogger<TorrentDownloadService> logger,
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
        logger, filenameEvaluator, dryRunInterceptor,
        httpClientProvider, eventPublisher, blocklistProvider, downloadClientConfig, timeProvider
    )
    {
        _striker = striker;
        _hardLinkFileService = hardLinkFileService;
        _queueRuleEvaluator = queueRuleEvaluator;
    }

    protected virtual Task<bool> IsAltSpeedLimitActiveAsync()
    {
        return Task.FromResult(false);
    }

    /// <summary>
    /// Runs the slow check, then the stall check; the first removal wins.
    /// </summary>
    protected async Task<(bool ShouldRemove, DeleteReason Reason, bool DeleteFromClient, bool ChangeCategory)> EvaluateDownloadRemoval(ITorrentItemWrapper wrapper)
    {
        (bool ShouldRemove, DeleteReason Reason, bool DeleteFromClient, bool ChangeCategory) result = await CheckIfSlow(wrapper);

        if (result.ShouldRemove)
        {
            return result;
        }

        return await CheckIfStuck(wrapper);
    }

    /// <summary>
    /// Alt-speed-limit probe for the slow rules.
    /// Only qBittorrent and Transmission report that state.
    /// </summary>
    protected virtual Func<Task<bool>>? GetAltSpeedLimitProbe() => null;

    protected virtual async Task<(bool ShouldRemove, DeleteReason Reason, bool DeleteFromClient, bool ChangeCategory)> CheckIfSlow(ITorrentItemWrapper wrapper)
    {
        if (!wrapper.IsDownloading())
        {
            _logger.LogTrace("skip slow check | download is not in downloading state | {Name}", wrapper.Name);
            return (false, DeleteReason.None, false, false);
        }

        if (wrapper.DownloadSpeed <= 0)
        {
            _logger.LogTrace("skip slow check | download speed is 0 | {Name}", wrapper.Name);
            return (false, DeleteReason.None, false, false);
        }

        return await _queueRuleEvaluator.EvaluateSlowRulesAsync(wrapper, GetAltSpeedLimitProbe());
    }

    protected virtual async Task<(bool ShouldRemove, DeleteReason Reason, bool DeleteFromClient, bool ChangeCategory)> CheckIfStuck(ITorrentItemWrapper wrapper)
    {
        ErroredConfig erroredConfig = ContextProvider.Get<QueueCleanerConfig>(nameof(QueueCleanerConfig)).Errored;

        if (erroredConfig.MaxStrikes > 0)
        {
            (bool ShouldRemove, DeleteReason Reason, bool DeleteFromClient, bool ChangeCategory)? erroredResult = await CheckIfErrored(wrapper, erroredConfig);

            if (erroredResult is not null)
            {
                return erroredResult.Value;
            }
        }

        if (!wrapper.IsStalled())
        {
            _logger.LogTrace("skip stalled check | download is not in stalled state | {Name}", wrapper.Name);
            return (false, DeleteReason.None, false, false);
        }

        return await _queueRuleEvaluator.EvaluateStallRulesAsync(wrapper);
    }

    /// <summary>
    /// Hook for clients that implement <see cref="IErrorRecoveryCapable"/>.
    /// Clients without that capability return null here, so the caller falls through to the stall check.
    /// </summary>
    protected virtual Task<(bool ShouldRemove, DeleteReason Reason, bool DeleteFromClient, bool ChangeCategory)?> CheckIfErrored(
        ITorrentItemWrapper wrapper,
        ErroredConfig erroredConfig)
    {
        return Task.FromResult<(bool ShouldRemove, DeleteReason Reason, bool DeleteFromClient, bool ChangeCategory)?>(null);
    }

    /// <summary>
    /// Strikes an errored download and asks the client to resume it, until the strike limit removes it.
    /// Returns null when the download isn't errored (or is private and ignored), so the caller falls through to the stall check.
    /// </summary>
    protected async Task<(bool ShouldRemove, DeleteReason Reason, bool DeleteFromClient, bool ChangeCategory)?> StrikeErroredAsync(
        ITorrentItemWrapper wrapper,
        ErroredConfig erroredConfig,
        Func<Task> resume)
    {
        if (!wrapper.IsErrored())
        {
            // A download that recovered is no longer errored
            await _striker.ResetStrikeAsync(wrapper.DownloadId, wrapper.Name, StrikeType.Errored);
            return null;
        }

        if (erroredConfig.IgnorePrivate && wrapper.IsPrivate)
        {
            _logger.LogTrace("skip errored check | download is private | {Name}", wrapper.Name);
            return null;
        }

        _logger.LogDebug(
            "download is errored | {Reason} | {Name}",
            string.IsNullOrWhiteSpace(wrapper.ErrorMessage) ? "no error reported by the client" : wrapper.ErrorMessage,
            wrapper.Name
        );

        bool shouldRemove = await _striker.StrikeAndCheckLimit(
            wrapper.DownloadId,
            wrapper.Name,
            erroredConfig.MaxStrikes,
            StrikeType.Errored
        );

        if (shouldRemove)
        {
            bool deleteFromClient = erroredConfig is { ChangeCategory: false, DeletePrivate: true };
            return (true, DeleteReason.Errored, deleteFromClient, erroredConfig.ChangeCategory);
        }

        try
        {
            await _dryRunInterceptor.InterceptAsync(resume);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "failed to resume errored download | {Name}", wrapper.Name);
        }

        return (false, DeleteReason.None, false, false);
    }

    /// <inheritdoc cref="ISeedingCleanupCapable.GetSeedingDownloads"/>
    public abstract Task<List<ITorrentItemWrapper>> GetSeedingDownloads();

    /// <inheritdoc cref="ISeedingCleanupCapable.StopDownload"/>
    public abstract Task StopDownload(IDownloadItem item);
}
