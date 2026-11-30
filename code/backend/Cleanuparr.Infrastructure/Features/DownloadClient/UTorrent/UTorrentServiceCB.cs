using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Extensions;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent.Extensions;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;

public partial class UTorrentService
{
    /// <inheritdoc/>
    public async Task<FileBlockingLookup> FindForFileBlockingAsync(string downloadId, IReadOnlyList<string> ignoredDownloads)
    {
        downloadId = downloadId.ToLowerInvariant();

        UTorrentItem? download = await _client.GetTorrentAsync(downloadId);
        BlockFilesResult result = new();

        if (download?.Hash is null)
        {
            _logger.LogDebug("Failed to find torrent {DownloadId} in the download client", downloadId);
            return new DecidedFileBlocking(result);
        }

        UTorrentProperties? properties = await _client.GetTorrentPropertiesAsync(downloadId);

        if (properties is null)
        {
            _logger.LogDebug("Failed to find torrent {DownloadId} in the download client", downloadId);
            return new DecidedFileBlocking(result);
        }

        result.IsPrivate = properties.IsPrivate;
        result.Found = true;
        result.Item = new UTorrentItemWrapper(download, properties, _timeProvider);
        SetDownloadClientContext();

        if (ignoredDownloads.Count > 0 &&
            (download.ShouldIgnore(ignoredDownloads) || properties.TrackerList.Any(x => x.ShouldIgnore(ignoredDownloads))))
        {
            _logger.LogInformation("skip | download is ignored | {Name}", download.Name);
            return new DecidedFileBlocking(result);
        }

        return new ScanFileBlocking(result, downloadId, download.Name);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<BlockableFile>?> GetBlockableFilesAsync(ScanFileBlocking scan)
    {
        List<UTorrentFile>? files = await _client.GetTorrentFilesAsync(scan.DownloadId);

        if (files?.Count is null or 0)
        {
            _logger.LogDebug("skip files check | no files found | {Name}", scan.Name);
            return null;
        }

        return files
            .Select((file, index) => new BlockableFile(index, file.Name, file.Name, file.Priority == 0
                ? FileBlockAction.AlreadySkipped
                : FileBlockAction.CheckBlocklist))
            .ToList();
    }

    /// <inheritdoc/>
    public async Task MarkFilesAsSkippedAsync(ScanFileBlocking scan, IReadOnlyList<int> indices, DeleteReason reason)
    {
        await _client.SetFilesPriorityAsync(scan.DownloadId, indices.ToList(), 0);
    }
}
