using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Extensions;
using Microsoft.Extensions.Logging;
using QBittorrent.Client;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;

public partial class QBitService
{
    /// <inheritdoc/>
    public async Task<FileBlockingLookup> FindForFileBlockingAsync(string downloadId, IReadOnlyList<string> ignoredDownloads)
    {
        TorrentInfo? download = (await _client.GetTorrentListAsync(new TorrentListQuery { Hashes = [downloadId] }))
            ?.FirstOrDefault();
        BlockFilesResult result = new();

        if (download is null)
        {
            _logger.LogDebug("failed to find torrent {DownloadId} in the {Name} download client", downloadId, _downloadClientConfig.Name);
            return new DecidedFileBlocking(result);
        }

        IReadOnlyList<TorrentTracker>? trackers = ignoredDownloads.Count > 0
            ? await GetTrackersAsync(downloadId)
            : [];

        if (trackers is null)
        {
            _logger.LogDebug("failed to find torrent {DownloadId} in the {Name} download client", downloadId, _downloadClientConfig.Name);
            return new DecidedFileBlocking(result);
        }

        bool? isPrivate = await GetIsPrivateAsync(download);

        if (isPrivate is null)
        {
            _logger.LogError("Failed to find torrent properties {Name}", download.Name);
            return new DecidedFileBlocking(result);
        }

        result.IsPrivate = isPrivate.Value;
        result.Found = true;
        result.Item = new QBitItemWrapper(download, trackers, isPrivate.Value);
        SetDownloadClientContext();

        if (ignoredDownloads.Count > 0 &&
            (download.ShouldIgnore(ignoredDownloads) || trackers.Any(x => x.ShouldIgnore(ignoredDownloads)) is true))
        {
            _logger.LogInformation("skip | download is ignored | {Name}", download.Name);
            return new DecidedFileBlocking(result);
        }

        return new ScanFileBlocking(result, downloadId, download.Name);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<BlockableFile>?> GetBlockableFilesAsync(ScanFileBlocking scan)
    {
        IReadOnlyList<TorrentContent>? files = await _client.GetTorrentContentsAsync(scan.DownloadId);

        if (files?.Count is null or 0)
        {
            _logger.LogDebug("skip files check | no files found | {Name}", scan.Name);
            return null;
        }

        List<BlockableFile> blockableFiles = [];

        foreach (TorrentContent file in files)
        {
            if (!file.Index.HasValue)
            {
                _logger.LogTrace("Skipping file with no index | {File}", file.Name);
                continue;
            }

            blockableFiles.Add(new BlockableFile(file.Index.Value, file.Name, file.Name, file.Priority is TorrentContentPriority.Skip
                ? FileBlockAction.AlreadySkipped
                : FileBlockAction.CheckBlocklist));
        }

        return blockableFiles;
    }

    /// <inheritdoc/>
    public async Task MarkFilesAsSkippedAsync(ScanFileBlocking scan, IReadOnlyList<int> indices, DeleteReason reason)
    {
        foreach (int fileIndex in indices)
        {
            await _client.SetFilePriorityAsync(scan.DownloadId, fileIndex, TorrentContentPriority.Skip);
        }
    }
}
