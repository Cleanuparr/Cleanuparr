using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Extensions;
using Microsoft.Extensions.Logging;
using Transmission.API.RPC.Arguments;
using Transmission.API.RPC.Entity;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.Transmission;

public partial class TransmissionService
{
    /// <inheritdoc/>
    public async Task<FileBlockingLookup> FindForFileBlockingAsync(string downloadId, IReadOnlyList<string> ignoredDownloads)
    {
        TorrentInfo? download = await GetTorrentAsync(downloadId);
        BlockFilesResult result = new();

        if (download?.Name is null)
        {
            _logger.LogDebug("Failed to find torrent {DownloadId} in the {Name} download client", downloadId, _downloadClientConfig.Name);
            return new DecidedFileBlocking(result);
        }

        if (ignoredDownloads.Count > 0 && download.ShouldIgnore(ignoredDownloads))
        {
            _logger.LogInformation("skip | download is ignored | {Name}", download.Name);
            return new DecidedFileBlocking(result);
        }

        result.IsPrivate = download.IsPrivate ?? false;
        result.Found = true;
        result.Item = new TransmissionItemWrapper(download);
        SetDownloadClientContext();

        return new TransmissionScanFileBlocking(result, downloadId, download.Name, download);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<BlockableFile>?> GetBlockableFilesAsync(ScanFileBlocking scan)
    {
        TorrentInfo download = ((TransmissionScanFileBlocking)scan).Download;

        if (download.Files is null || download.Files.Length == 0 || download.FileStats is null || download.FileStats.Length == 0)
        {
            _logger.LogDebug("skip files check | no files found | {Name}", scan.Name);
            return Task.FromResult<IReadOnlyList<BlockableFile>?>(null);
        }

        List<BlockableFile> files = [];

        for (int i = 0; i < download.Files.Length; i++)
        {
            if (download.FileStats?[i].Wanted == null)
            {
                _logger.LogTrace("Skipping file with no stats | {File}", download.Files[i].Name);
                continue;
            }

            files.Add(new BlockableFile(i, download.Files[i].Name!, download.Files[i].Name!, download.FileStats[i].Wanted!.Value
                ? FileBlockAction.CheckBlocklist
                : FileBlockAction.AlreadySkipped));
        }

        return Task.FromResult<IReadOnlyList<BlockableFile>?>(files);
    }

    /// <inheritdoc/>
    public async Task MarkFilesAsSkippedAsync(ScanFileBlocking scan, IReadOnlyList<int> indices, DeleteReason reason)
    {
        TorrentInfo download = ((TransmissionScanFileBlocking)scan).Download;

        await _client.TorrentSetAsync(new TorrentSettings
        {
            Ids = [download.Id],
            FilesUnwanted = indices.Select(i => (long)i).ToArray(),
        });
    }
}
