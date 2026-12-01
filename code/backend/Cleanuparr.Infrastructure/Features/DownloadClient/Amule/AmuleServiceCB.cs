using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Persistence.Models.Configuration.MalwareBlocker;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.Amule;

public partial class AmuleService
{
    /// <inheritdoc/>
    /// <remarks>An aMule download is one file, so a blocked name blocks the whole download.</remarks>
    public override async Task<BlockFilesResult> BlockUnwantedFilesAsync(string downloadId, IReadOnlyList<string> ignoredDownloads)
    {
        BlockFilesResult result = new();
        AmuleItemWrapper? download = await FindDownloadAsync(downloadId);

        if (download is null)
        {
            _logger.LogDebug("failed to find download {DownloadId} in the {Name} download client", downloadId, _downloadClientConfig.Name);
            return result;
        }

        result.Found = true;
        result.Item = download;
        SetDownloadClientContext();

        if (download.IsIgnored(ignoredDownloads))
        {
            _logger.LogInformation("skip | download is ignored | {Name}", download.Name);
            return result;
        }

        ContentBlockerConfig malwareBlockerConfig = ContextProvider.Get<ContentBlockerConfig>();

        List<(int Index, string ValidationName, string LogName, FileBlockAction Action)> scanItems =
            [(0, download.Name, download.Name, FileBlockAction.CheckBlocklist)];

        await ApplyFileBlockingAsync(result, download.Name, scanItems, malwareBlockerConfig.DeleteIfAnyFileBlocked, _ => Task.CompletedTask);

        return result;
    }
}
