using Cleanuparr.Domain.Entities.Deluge.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Extensions;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Persistence.Models.Configuration.MalwareBlocker;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.Deluge;

public partial class DelugeService
{
    /// <inheritdoc/>
    public async Task<FileBlockingLookup> FindForFileBlockingAsync(string downloadId, IReadOnlyList<string> ignoredDownloads)
    {
        downloadId = downloadId.ToLowerInvariant();

        DownloadStatus? download = await _client.GetTorrentStatus(downloadId);
        BlockFilesResult result = new();

        if (download?.Hash is null || download?.Name is null)
        {
            _logger.LogDebug("failed to find torrent {DownloadId} in the {Name} download client", downloadId, _downloadClientConfig.Name);
            return new DecidedFileBlocking(result);
        }

        result.IsPrivate = download.Private;
        result.Found = true;
        result.Item = new DelugeItemWrapper(download);
        SetDownloadClientContext();

        if (ignoredDownloads.Count > 0 && download.ShouldIgnore(ignoredDownloads))
        {
            _logger.LogInformation("skip | download is ignored | {Name}", download.Name);
            return new DecidedFileBlocking(result);
        }

        return new DelugeScanFileBlocking(result, downloadId, download.Name);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<BlockableFile>?> GetBlockableFilesAsync(ScanFileBlocking scan)
    {
        DelugeScanFileBlocking delugeScan = (DelugeScanFileBlocking)scan;
        DelugeContents? contents = null;

        try
        {
            contents = await _client.GetTorrentFiles(scan.DownloadId);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "failed to find files in the download client | {Name}", scan.Name);
        }

        if (contents is null)
        {
            return null;
        }

        // Deluge's priority API takes the full per-file vector, so keep every original priority
        List<BlockableFile> files = [];

        ProcessFiles(contents.Contents, (name, file) =>
        {
            delugeScan.OriginalPriorities[file.Index] = file.Priority;
            files.Add(new BlockableFile(file.Index, name, file.Path, file.Priority is 0
                ? FileBlockAction.AlreadySkipped
                : FileBlockAction.CheckBlocklist));
        });

        return files;
    }

    /// <inheritdoc/>
    public async Task MarkFilesAsSkippedAsync(ScanFileBlocking scan, IReadOnlyList<int> indices, DeleteReason reason)
    {
        DelugeScanFileBlocking delugeScan = (DelugeScanFileBlocking)scan;
        ContentBlockerConfig malwareBlockerConfig = ContextProvider.Get<ContentBlockerConfig>();

        // Zeroing every priority before removal crashes Deluge (#281); a kept private torrent still needs it
        bool staysInClient = scan.Result.IsPrivate && !malwareBlockerConfig.DeletePrivate;
        if (reason is DeleteReason.AllFilesBlocked && !staysInClient)
        {
            return;
        }

        HashSet<int> unwantedLookup = [..indices];
        List<int> sortedPriorities = delugeScan.OriginalPriorities
            .OrderBy(x => x.Key)
            .Select(x => unwantedLookup.Contains(x.Key) ? 0 : x.Value)
            .ToList();

        await _client.ChangeFilesPriority(scan.DownloadId, sortedPriorities);
    }
}
