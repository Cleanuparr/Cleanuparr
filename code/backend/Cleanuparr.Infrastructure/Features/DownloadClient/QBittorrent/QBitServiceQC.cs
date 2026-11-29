using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Extensions;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Persistence.Models.Configuration.QueueCleaner;
using Microsoft.Extensions.Logging;
using QBittorrent.Client;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;

public partial class QBitService
{
    /// <inheritdoc/>
    public override async Task<DownloadCheckResult> ShouldRemoveFromArrQueueAsync(string downloadId, IReadOnlyList<string> ignoredDownloads)
    {
        DownloadCheckResult result = new();
        TorrentInfo? download = (await _client.GetTorrentListAsync(new TorrentListQuery { Hashes = [downloadId] }))
            ?.FirstOrDefault();

        if (download is null)
        {
            _logger.LogDebug("Failed to find torrent {DownloadId} in the {Name} download client", downloadId, _downloadClientConfig.Name);
            return result;
        }

        IReadOnlyList<TorrentTracker>? trackers = await GetTrackersAsync(downloadId);

        if (trackers is null)
        {
            _logger.LogDebug("Failed to find torrent {DownloadId} in the {Name} download client", downloadId, _downloadClientConfig.Name);
            return result;
        }

        TorrentProperties? torrentProperties = await _client.GetTorrentPropertiesAsync(downloadId);

        if (torrentProperties is null)
        {
            _logger.LogError("Failed to find torrent properties for {Name}", download.Name);
            return result;
        }

        result.IsPrivate = torrentProperties.AdditionalData.TryGetValue("is_private", out var dictValue) &&
                           bool.TryParse(dictValue?.ToString(), out bool boolValue)
                           && boolValue;
        
        result.Found = true;
        SetDownloadClientContext();

        // Create ITorrentItem wrapper for consistent interface usage
        QBitItemWrapper torrent = new(download, trackers, result.IsPrivate);
        result.Item = torrent;

        if (torrent.IsIgnored(ignoredDownloads))
        {
            _logger.LogInformation("skip | download is ignored | {Name}", torrent.Name);
            return result;
        }

        IReadOnlyList<TorrentContent>? files = await _client.GetTorrentContentsAsync(downloadId);

        if (files?.Count is > 0 && files.All(x => x.Priority is TorrentContentPriority.Skip))
        {
            result.ShouldRemove = true;

            // if all files were blocked by qBittorrent
            if (download is { CompletionOn: not null, Downloaded: null or 0 })
            {
                _logger.LogDebug("all files are unwanted by qBit | removing download | {Name}", torrent.Name);
                result.DeleteReason = DeleteReason.AllFilesSkippedByQBit;
                result.DeleteFromClient = true;
                return result;
            }

            // remove if all files are unwanted
            _logger.LogDebug("all files are unwanted | removing download | {Name}", torrent.Name);
            result.DeleteReason = DeleteReason.AllFilesSkipped;
            result.DeleteFromClient = true;
            return result;
        }

        (result.ShouldRemove, result.DeleteReason, result.DeleteFromClient, result.ChangeCategory) = await EvaluateDownloadRemoval(torrent);

        return result;
    }

    /// <inheritdoc/>
    protected override Task<(bool ShouldRemove, DeleteReason Reason, bool DeleteFromClient, bool ChangeCategory)?> CheckIfErrored(
        ITorrentItemWrapper wrapper,
        ErroredConfig erroredConfig) =>
        StrikeErroredAsync(wrapper, erroredConfig, () => ResumeDownload(wrapper));

    /// <inheritdoc/>
    public bool IsMetadataDownloading(ITorrentItemWrapper torrent) => ((QBitItemWrapper)torrent).IsMetadataDownloading();

    /// <summary>
    /// qBittorrent can stall on metadata before any content arrives.
    /// That stall gets its own strike before the shared stall check.
    /// </summary>
    protected override async Task<(bool ShouldRemove, DeleteReason Reason, bool DeleteFromClient, bool ChangeCategory)> CheckIfStuck(ITorrentItemWrapper wrapper)
    {
        if (!IsMetadataDownloading(wrapper))
        {
            return await base.CheckIfStuck(wrapper);
        }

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