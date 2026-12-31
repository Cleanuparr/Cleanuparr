using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;

public partial class RTorrentService
{
    /// <inheritdoc/>
    public async Task<FileBlockingLookup> FindForFileBlockingAsync(string downloadId, IReadOnlyList<string> ignoredDownloads)
    {
        // rTorrent uses uppercase hashes
        downloadId = downloadId.ToUpperInvariant();

        RTorrentTorrent? download = await _client.GetTorrentAsync(downloadId);
        BlockFilesResult result = new();

        if (download?.Hash is null)
        {
            _logger.LogDebug("failed to find torrent {DownloadId} in the {Name} download client", downloadId, _downloadClientConfig.Name);
            return new DecidedFileBlocking(result);
        }

        result.IsPrivate = download.IsPrivate == 1;
        result.Found = true;
        SetDownloadClientContext();

        List<string>? trackers = ignoredDownloads.Count > 0
            ? await _client.GetTrackersAsync(downloadId)
            : [];

        if (trackers is null)
        {
            _logger.LogDebug("skip | torrent no longer exists in the download client | {Name}", download.Name);
            return new DecidedFileBlocking(new BlockFilesResult { IsPrivate = result.IsPrivate });
        }

        var torrentWrapper = new RTorrentItemWrapper(download, trackers, _timeProvider, _downloadClientConfig.UseFloodTags);
        result.Item = torrentWrapper;

        if (ignoredDownloads.Count > 0 && torrentWrapper.IsIgnored(ignoredDownloads))
        {
            _logger.LogInformation("skip | download is ignored | {name}", download.Name);
            return new DecidedFileBlocking(result);
        }

        return new ScanFileBlocking(result, downloadId, download.Name);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<BlockableFile>?> GetBlockableFilesAsync(ScanFileBlocking scan)
    {
        List<RTorrentFile>? files;

        try
        {
            files = await _client.GetTorrentFilesAsync(scan.DownloadId);
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "failed to find files in the download client | {Name}", scan.Name);
            return null;
        }

        if (files is null or { Count: 0 })
        {
            return null;
        }

        return files
            .Select(file => new BlockableFile(file.Index, Path.GetFileName(file.Path), file.Path, file.Priority == 0
                ? FileBlockAction.AlreadySkipped
                : FileBlockAction.CheckBlocklist))
            .ToList();
    }

    /// <inheritdoc/>
    public async Task MarkFilesAsSkippedAsync(ScanFileBlocking scan, IReadOnlyList<int> indices, DeleteReason reason)
    {
        foreach (int index in indices)
        {
            await _client.SetFilePriorityAsync(scan.DownloadId, index, 0);
        }
    }
}
