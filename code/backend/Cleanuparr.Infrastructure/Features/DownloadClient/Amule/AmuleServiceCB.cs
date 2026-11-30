using Cleanuparr.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.Amule;

public partial class AmuleService
{
    /// <inheritdoc/>
    public async Task<FileBlockingLookup> FindForFileBlockingAsync(string downloadId, IReadOnlyList<string> ignoredDownloads)
    {
        BlockFilesResult result = new();
        AmuleItemWrapper? download = await FindDownloadAsync(downloadId);

        if (download is null)
        {
            _logger.LogDebug("failed to find download {DownloadId} in the {Name} download client", downloadId, _downloadClientConfig.Name);
            return new DecidedFileBlocking(result);
        }

        result.Found = true;
        result.Item = download;
        SetDownloadClientContext();

        if (download.IsIgnored(ignoredDownloads))
        {
            _logger.LogInformation("skip | download is ignored | {Name}", download.Name);
            return new DecidedFileBlocking(result);
        }

        return new ScanFileBlocking(result, downloadId, download.Name);
    }

    /// <inheritdoc/>
    /// <remarks>An aMule download is one file, so a blocked name blocks the whole download.</remarks>
    public Task<IReadOnlyList<BlockableFile>?> GetBlockableFilesAsync(ScanFileBlocking scan) =>
        Task.FromResult<IReadOnlyList<BlockableFile>?>([new BlockableFile(0, scan.Name, scan.Name, FileBlockAction.CheckBlocklist)]);

    /// <inheritdoc/>
    public Task MarkFilesAsSkippedAsync(ScanFileBlocking scan, IReadOnlyList<int> indices, DeleteReason reason) =>
        Task.CompletedTask;
}
