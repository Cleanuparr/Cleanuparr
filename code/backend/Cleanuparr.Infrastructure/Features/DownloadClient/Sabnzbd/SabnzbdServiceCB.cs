using Cleanuparr.Domain.Entities.Sabnzbd;
using Cleanuparr.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.Sabnzbd;

public partial class SabnzbdService
{
    /// <summary>
    /// SABnzbd has no way to stop fetching individual files before a job finishes - the whole NZB is already pulled
    /// from Usenet by the time Cleanuparr can act. Instead, this scans a completed job's output files on disk and
    /// deletes the ones that match the blocklist, reusing the same scanning engine every other client uses.
    /// </summary>
    /// <inheritdoc/>
    public async Task<FileBlockingLookup> FindForFileBlockingAsync(string downloadId, IReadOnlyList<string> ignoredDownloads)
    {
        BlockFilesResult result = new();
        (SabnzbdQueueSlot? queueSlot, SabnzbdHistorySlot? historySlot) = await FindAsync(downloadId);

        if (queueSlot is null && historySlot is null)
        {
            _logger.LogDebug("Failed to find download {DownloadId} in the {Name} download client", downloadId, _downloadClientConfig.Name);
            return new DecidedFileBlocking(result);
        }

        // Still downloading, or finished but not successfully: nothing to scan yet, but it IS in this
        // client, so report Found so the caller doesn't log a false "not found in any client" warning.
        if (historySlot is not { Status: "Completed" } || string.IsNullOrEmpty(historySlot.Storage))
        {
            result.Found = true;
            result.IsPrivate = false;
            result.Item = queueSlot is not null
                ? new SabnzbdItemWrapper(queueSlot)
                : new SabnzbdItemWrapper(historySlot!);
            SetDownloadClientContext();
            _logger.LogDebug("skip | download is not a completed SABnzbd history item | {DownloadId}", downloadId);
            return new DecidedFileBlocking(result);
        }

        SabnzbdItemWrapper torrent = new(historySlot);
        result.Found = true;
        result.IsPrivate = false;
        result.Item = torrent;
        SetDownloadClientContext();

        if (ignoredDownloads.Count > 0 && torrent.IsIgnored(ignoredDownloads))
        {
            _logger.LogInformation("skip | download is ignored | {Name}", torrent.Name);
            return new DecidedFileBlocking(result);
        }

        string storagePath = RemapAndTrim(historySlot.Storage);
        string[] files;

        if (File.Exists(storagePath))
        {
            files = [storagePath];
        }
        else if (Directory.Exists(storagePath))
        {
            files = Directory.GetFiles(storagePath, "*", SearchOption.AllDirectories);
        }
        else
        {
            _logger.LogDebug("skip files check | storage not found | {Name}", torrent.Name);
            return new DecidedFileBlocking(result);
        }

        if (files.Length is 0)
        {
            _logger.LogDebug("skip files check | no files found | {Name}", torrent.Name);
            return new DecidedFileBlocking(result);
        }

        return new SabnzbdScanFileBlocking(result, downloadId, torrent.Name, files);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<BlockableFile>?> GetBlockableFilesAsync(ScanFileBlocking scan)
    {
        string[] files = ((SabnzbdScanFileBlocking)scan).Files;

        IReadOnlyList<BlockableFile> blockableFiles = files
            .Select((file, index) => new BlockableFile(index, Path.GetFileName(file), file, FileBlockAction.CheckBlocklist))
            .ToList();

        return Task.FromResult<IReadOnlyList<BlockableFile>?>(blockableFiles);
    }

    /// <inheritdoc/>
    public Task MarkFilesAsSkippedAsync(ScanFileBlocking scan, IReadOnlyList<int> indices, DeleteReason reason)
    {
        string[] files = ((SabnzbdScanFileBlocking)scan).Files;

        foreach (int index in indices)
        {
            TryDeleteFiles(files[index], failOnNotFound: false);
        }

        return Task.CompletedTask;
    }
}
