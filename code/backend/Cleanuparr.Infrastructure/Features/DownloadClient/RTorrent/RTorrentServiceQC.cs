using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;

public partial class RTorrentService
{
    /// <inheritdoc/>
    public async Task<QueueItemLookup> FindQueueItemAsync(string downloadId, IReadOnlyList<string> ignoredDownloads)
    {
        // rTorrent uses uppercase hashes
        downloadId = downloadId.ToUpperInvariant();

        DownloadCheckResult result = new();

        RTorrentTorrent? download = await _client.GetTorrentAsync(downloadId);

        if (string.IsNullOrEmpty(download?.Hash))
        {
            _logger.LogDebug("Failed to find torrent {DownloadId} in the {Name} download client", downloadId, _downloadClientConfig.Name);
            return new DecidedLookup(result);
        }

        result.IsPrivate = download.IsPrivate == 1;
        result.Found = true;
        SetDownloadClientContext();

        List<string>? trackers;
        try
        {
            trackers = ignoredDownloads.Count > 0
                ? await _client.GetTrackersAsync(downloadId)
                : [];
        }
        catch (RTorrentClientException exception) when (RTorrentClient.IsTorrentNotFoundError(exception))
        {
            trackers = null;
        }

        if (trackers is null)
        {
            _logger.LogDebug("skip | torrent no longer exists in the download client | {name}", download.Name);
            return new DecidedLookup(new DownloadCheckResult { IsPrivate = result.IsPrivate });
        }

        RTorrentItemWrapper torrent = new(download, trackers, _timeProvider, _downloadClientConfig.UseFloodTags);
        result.Item = torrent;

        if (torrent.IsIgnored(ignoredDownloads))
        {
            result.IsIgnored = true;
            _logger.LogInformation("skip | download is ignored | {name}", torrent.Name);
            return new DecidedLookup(result);
        }

        List<RTorrentFile>? files;
        try
        {
            files = await _client.GetTorrentFilesAsync(downloadId);
        }
        catch (RTorrentClientException exception) when (RTorrentClient.IsTorrentNotFoundError(exception))
        {
            files = null;
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "failed to find files in the download client | {name}", torrent.Name);
            return new DecidedLookup(result);
        }

        if (files is null)
        {
            _logger.LogDebug("skip | torrent no longer exists in the download client | {name}", torrent.Name);
            return new DecidedLookup(new DownloadCheckResult { IsPrivate = result.IsPrivate });
        }

        // Check if all files are skipped (priority = 0)
        bool hasActiveFiles = files.Any(f => f.Priority > 0);

        if (files.Count > 0 && !hasActiveFiles)
        {
            // remove if all files are unwanted
            _logger.LogTrace("all files are unwanted | removing download | {name}", torrent.Name);
            result.ShouldRemove = true;
            result.DeleteReason = DeleteReason.AllFilesSkipped;
            result.DeleteFromClient = true;
            return new DecidedLookup(result);
        }

        return new EvaluateLookup(result, torrent);
    }
}
