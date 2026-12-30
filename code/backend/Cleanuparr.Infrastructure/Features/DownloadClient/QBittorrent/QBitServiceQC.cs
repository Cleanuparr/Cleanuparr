using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Extensions;
using Microsoft.Extensions.Logging;
using QBittorrent.Client;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;

public partial class QBitService
{
    /// <inheritdoc/>
    public async Task<QueueItemLookup> FindQueueItemAsync(string downloadId, IReadOnlyList<string> ignoredDownloads)
    {
        DownloadCheckResult result = new();
        TorrentInfo? download = (await _client.GetTorrentListAsync(new TorrentListQuery { Hashes = [downloadId] }))
            ?.FirstOrDefault();

        if (download is null)
        {
            _logger.LogDebug("Failed to find torrent {DownloadId} in the {Name} download client", downloadId, _downloadClientConfig.Name);
            return new DecidedLookup(result);
        }

        IReadOnlyList<TorrentTracker>? trackers = ignoredDownloads.Count > 0
            ? await GetTrackersAsync(downloadId)
            : [];

        if (trackers is null)
        {
            _logger.LogDebug("Failed to find torrent {DownloadId} in the {Name} download client", downloadId, _downloadClientConfig.Name);
            return new DecidedLookup(result);
        }

        bool? isPrivate = await GetIsPrivateAsync(download);

        if (isPrivate is null)
        {
            _logger.LogError("Failed to find torrent properties for {Name}", download.Name);
            return new DecidedLookup(result);
        }

        result.IsPrivate = isPrivate.Value;
        result.Found = true;
        SetDownloadClientContext();

        // Create ITorrentItem wrapper for consistent interface usage
        QBitItemWrapper torrent = new(download, trackers, isPrivate.Value);
        result.Item = torrent;

        if (torrent.IsIgnored(ignoredDownloads))
        {
            _logger.LogInformation("skip | download is ignored | {Name}", torrent.Name);
            return new DecidedLookup(result);
        }

        IReadOnlyList<TorrentContent>? files = await _client.GetTorrentContentsAsync(downloadId);

        if (files is null)
        {
            _logger.LogDebug("Failed to find torrent {DownloadId} in the {Name} download client", downloadId, _downloadClientConfig.Name);
            return new DecidedLookup(new DownloadCheckResult { IsPrivate = isPrivate.Value });
        }

        if (files.Count > 0 && files.All(x => x.Priority is TorrentContentPriority.Skip))
        {
            result.ShouldRemove = true;

            // if all files were blocked by qBittorrent
            if (download is { CompletionOn: not null, Downloaded: null or 0 })
            {
                _logger.LogDebug("all files are unwanted by qBit | removing download | {Name}", torrent.Name);
                result.DeleteReason = DeleteReason.AllFilesSkippedByQBit;
                result.DeleteFromClient = true;
                return new DecidedLookup(result);
            }

            // remove if all files are unwanted
            _logger.LogDebug("all files are unwanted | removing download | {Name}", torrent.Name);
            result.DeleteReason = DeleteReason.AllFilesSkipped;
            result.DeleteFromClient = true;
            return new DecidedLookup(result);
        }

        return new EvaluateLookup(result, torrent);
    }

    /// <inheritdoc/>
    public bool IsMetadataDownloading(ITorrentItemWrapper torrent) => ((QBitItemWrapper)torrent).IsMetadataDownloading();
}
