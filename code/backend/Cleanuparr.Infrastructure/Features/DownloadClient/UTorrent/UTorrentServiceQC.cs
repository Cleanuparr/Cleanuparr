using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent.Extensions;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;

public partial class UTorrentService
{
    /// <inheritdoc/>
    public async Task<QueueItemLookup> FindQueueItemAsync(string downloadId, IReadOnlyList<string> ignoredDownloads)
    {
        List<UTorrentFile>? files = null;
        DownloadCheckResult result = new();

        UTorrentItem? download = await FindTorrentAsync(downloadId);

        if (download?.Hash is null)
        {
            _logger.LogDebug("Failed to find torrent {DownloadId} in the {Name} download client", downloadId, _downloadClientConfig.Name);
            return new DecidedLookup(result);
        }

        UTorrentProperties? properties = await _client.GetTorrentPropertiesAsync(downloadId);

        if (properties is null)
        {
            _logger.LogDebug("Failed to find torrent {DownloadId} in the {Name} download client", downloadId, _downloadClientConfig.Name);
            return new DecidedLookup(result);
        }

        result.IsPrivate = properties.IsPrivate;
        result.Found = true;
        SetDownloadClientContext();

        // Create ITorrentItem wrapper for consistent interface usage
        UTorrentItemWrapper torrent = new(download, properties, _timeProvider);
        result.Item = torrent;

        if (torrent.IsIgnored(ignoredDownloads))
        {
            result.IsIgnored = true;
            _logger.LogInformation("skip | download is ignored | {Name}", torrent.Name);
            return new DecidedLookup(result);
        }

        try
        {
            files = await _client.GetTorrentFilesAsync(downloadId);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Failed to get files for torrent {DownloadId} in the download client", downloadId);
        }

        if ((files is null or { Count: 0 }) && !await IsTorrentStillPresentAsync(downloadId))
        {
            _logger.LogDebug("skip | torrent no longer exists in the download client | {Name}", torrent.Name);
            return new DecidedLookup(new DownloadCheckResult { IsPrivate = result.IsPrivate });
        }

        bool shouldRemove = files?.Count > 0;

        foreach (var file in files ?? [])
        {
            if (file.Priority > 0) // 0 = skip, >0 = wanted
            {
                shouldRemove = false;
                break;
            }
        }

        if (shouldRemove)
        {
            // remove if all files are unwanted
            _logger.LogDebug("all files are unwanted | removing download | {Name}", torrent.Name);
            result.ShouldRemove = true;
            result.DeleteReason = DeleteReason.AllFilesSkipped;
            result.DeleteFromClient = true;
            return new DecidedLookup(result);
        }

        return new EvaluateLookup(result, torrent);
    }

    private async Task<bool> IsTorrentStillPresentAsync(string downloadId)
    {
        try
        {
            if (!_torrentListRefreshed)
            {
                ClearTorrentList();
                _torrentListRefreshed = true;
            }

            UTorrentItem? download = await FindTorrentAsync(downloadId);
            return download?.Hash is not null;
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "failed to confirm torrent {DownloadId} in the download client", downloadId);
            return true;
        }
    }
}
