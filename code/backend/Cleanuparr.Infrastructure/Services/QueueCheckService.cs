using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.ItemStriker;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Infrastructure.Services.Interfaces;
using Cleanuparr.Persistence.Models.Configuration.QueueCleaner;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Services;

/// <inheritdoc cref="IQueueCheckService" />
public sealed class QueueCheckService : IQueueCheckService
{
    private readonly ILogger<QueueCheckService> _logger;
    private readonly IStriker _striker;
    private readonly IQueueRuleEvaluator _queueRuleEvaluator;
    private readonly IDryRunInterceptor _dryRunInterceptor;

    public QueueCheckService(
        ILogger<QueueCheckService> logger,
        IStriker striker,
        IQueueRuleEvaluator queueRuleEvaluator,
        IDryRunInterceptor dryRunInterceptor
    )
    {
        _logger = logger;
        _striker = striker;
        _queueRuleEvaluator = queueRuleEvaluator;
        _dryRunInterceptor = dryRunInterceptor;
    }

    /// <inheritdoc/>
    public async Task<DownloadCheckResult> CheckAsync(IQueueCheckCapable client, string downloadId, IReadOnlyList<string> ignoredDownloads)
    {
        QueueItemLookup lookup = await client.FindQueueItemAsync(downloadId, ignoredDownloads);

        switch (lookup)
        {
            case DecidedLookup decided:
                return decided.Result;
            case EvaluateLookup evaluate:
                (evaluate.Result.ShouldRemove, evaluate.Result.DeleteReason, evaluate.Result.DeleteFromClient, evaluate.Result.ChangeCategory) =
                    await EvaluateDownloadRemoval(client, evaluate.Torrent);
                return evaluate.Result;
            default:
                throw new ArgumentOutOfRangeException(nameof(lookup), lookup.GetType().Name, "unknown queue item lookup");
        }
    }

    /// <summary>
    /// Runs the slow check, then the stall check; the first removal wins.
    /// </summary>
    private async Task<(bool ShouldRemove, DeleteReason Reason, bool DeleteFromClient, bool ChangeCategory)> EvaluateDownloadRemoval(
        IQueueCheckCapable client,
        ITorrentItemWrapper wrapper)
    {
        (bool ShouldRemove, DeleteReason Reason, bool DeleteFromClient, bool ChangeCategory) result = await CheckIfSlow(client, wrapper);

        if (result.ShouldRemove)
        {
            return result;
        }

        if (client is IMetadataStallCapable metadataStallCapable && metadataStallCapable.IsMetadataDownloading(wrapper))
        {
            return await CheckIfMetadataStalled(wrapper);
        }

        return await CheckIfStuck(client, wrapper);
    }

    private async Task<(bool ShouldRemove, DeleteReason Reason, bool DeleteFromClient, bool ChangeCategory)> CheckIfSlow(
        IQueueCheckCapable client,
        ITorrentItemWrapper wrapper)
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

        Func<Task<bool>>? altSpeedProbe = client is IAltSpeedLimitCapable altSpeedCapable ? altSpeedCapable.IsAltSpeedLimitActiveAsync : null;

        return await _queueRuleEvaluator.EvaluateSlowRulesAsync(wrapper, altSpeedProbe);
    }

    private async Task<(bool ShouldRemove, DeleteReason Reason, bool DeleteFromClient, bool ChangeCategory)> CheckIfStuck(
        IQueueCheckCapable client,
        ITorrentItemWrapper wrapper)
    {
        ErroredConfig erroredConfig = ContextProvider.Get<QueueCleanerConfig>(nameof(QueueCleanerConfig)).Errored;

        if (erroredConfig.MaxStrikes > 0 && client is IErrorRecoveryCapable errorRecoveryCapable)
        {
            (bool ShouldRemove, DeleteReason Reason, bool DeleteFromClient, bool ChangeCategory)? erroredResult =
                await CheckIfErrored(errorRecoveryCapable, wrapper, erroredConfig);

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
    /// Strikes an errored download and asks the client to resume it, until the strike limit removes it.
    /// Returns null when the download isn't errored (or is private and ignored), so the caller falls through to the stall check.
    /// </summary>
    private async Task<(bool ShouldRemove, DeleteReason Reason, bool DeleteFromClient, bool ChangeCategory)?> CheckIfErrored(
        IErrorRecoveryCapable errorRecoveryCapable,
        ITorrentItemWrapper wrapper,
        ErroredConfig erroredConfig)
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
            Func<Task> resume = () => errorRecoveryCapable.ResumeDownload(wrapper);
            await _dryRunInterceptor.InterceptAsync(resume);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "failed to resume errored download | {Name}", wrapper.Name);
        }

        return (false, DeleteReason.None, false, false);
    }

    /// <summary>
    /// A torrent can stall on metadata before any content arrives.
    /// That stall gets its own strike before the shared stall check.
    /// </summary>
    private async Task<(bool ShouldRemove, DeleteReason Reason, bool DeleteFromClient, bool ChangeCategory)> CheckIfMetadataStalled(ITorrentItemWrapper wrapper)
    {
        QueueCleanerConfig queueCleanerConfig = ContextProvider.Get<QueueCleanerConfig>(nameof(QueueCleanerConfig));

        if (queueCleanerConfig.DownloadingMetadataMaxStrikes <= 0)
        {
            return (false, DeleteReason.None, false, false);
        }

        bool shouldRemove = await _striker.StrikeAndCheckLimit(
            wrapper.DownloadId,
            wrapper.Name,
            queueCleanerConfig.DownloadingMetadataMaxStrikes,
            StrikeType.DownloadingMetadata
        );

        return (shouldRemove, DeleteReason.DownloadingMetadata, shouldRemove, false);
    }
}
