using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.Amule;

public partial class AmuleService
{
    /// <inheritdoc/>
    public async Task<QueueItemLookup> FindQueueItemAsync(string downloadId, IReadOnlyList<string> ignoredDownloads)
    {
        DownloadCheckResult result = new();
        AmuleItemWrapper? torrent = await FindDownloadAsync(downloadId);

        if (torrent is null)
        {
            _logger.LogDebug("Failed to find download {DownloadId} in the {Name} download client", downloadId, _downloadClientConfig.Name);
            return new DecidedLookup(result);
        }

        result.Found = true;
        result.Item = torrent;
        SetDownloadClientContext();

        if (torrent.IsIgnored(ignoredDownloads))
        {
            result.IsIgnored = true;
            _logger.LogInformation("skip | download is ignored | {Name}", torrent.Name);
            return new DecidedLookup(result);
        }

        return new EvaluateLookup(result, torrent);
    }
}
