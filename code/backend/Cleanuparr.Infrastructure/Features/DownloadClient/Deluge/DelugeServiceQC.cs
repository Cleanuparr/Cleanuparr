using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.Deluge.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Extensions;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.Deluge;

public partial class DelugeService
{
    /// <inheritdoc/>
    public async Task<QueueItemLookup> FindQueueItemAsync(string downloadId, IReadOnlyList<string> ignoredDownloads)
    {
        downloadId = downloadId.ToLowerInvariant();

        DelugeContents? contents = null;
        DownloadCheckResult result = new();

        DownloadStatus? download = await _client.GetTorrentStatus(downloadId);

        if (download?.Hash is null)
        {
            _logger.LogDebug("Failed to find torrent {DownloadId} in the {Name} download client", downloadId, _downloadClientConfig.Name);
            return new DecidedLookup(result);
        }

        result.IsPrivate = download.Private;
        result.Found = true;
        SetDownloadClientContext();

        // Create ITorrentItem wrapper for consistent interface usage
        DelugeItemWrapper torrent = new(download);
        result.Item = torrent;

        if (torrent.IsIgnored(ignoredDownloads))
        {
            result.IsIgnored = true;
            _logger.LogInformation("skip | download is ignored | {name}", torrent.Name);
            return new DecidedLookup(result);
        }

        try
        {
            contents = await _client.GetTorrentFiles(downloadId);
        }
        catch (OperationCanceledException exception) when (IsJobCancellation(exception))
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "failed to find files in the download client | {name}", torrent.Name);
        }

        if (contents is null)
        {
            if (!await IsTorrentStillPresentAsync(downloadId, torrent.Name))
            {
                _logger.LogDebug("skip | torrent no longer exists in the download client | {name}", torrent.Name);
                return new DecidedLookup(new DownloadCheckResult { IsPrivate = result.IsPrivate });
            }

            return new EvaluateLookup(result, torrent);
        }

        bool shouldRemove = contents?.Contents?.Count > 0;

        ProcessFiles(contents?.Contents, (_, file) =>
        {
            if (file.Priority > 0)
            {
                shouldRemove = false;
            }
        });

        if (shouldRemove)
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

    // HttpClient timeouts arrive as TaskCanceledException; other cancellations end the job.
    private static bool IsJobCancellation(OperationCanceledException exception) =>
        exception is not TaskCanceledException;

    private async Task<bool> IsTorrentStillPresentAsync(string downloadId, string? name)
    {
        try
        {
            DownloadStatus? status = await _client.GetTorrentStatus(downloadId);
            return status?.Hash is not null;
        }
        catch (OperationCanceledException exception) when (IsJobCancellation(exception))
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "failed to confirm torrent {downloadId} in the download client | {name}", downloadId, name);
            return true;
        }
    }
}
