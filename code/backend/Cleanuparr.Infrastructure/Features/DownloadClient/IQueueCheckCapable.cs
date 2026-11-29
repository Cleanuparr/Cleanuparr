namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// Download clients that can look up an *arr queue item.
/// Implemented by every current client (torrent and usenet).
/// </summary>
public interface IQueueCheckCapable : IDownloadService
{
    /// <summary>
    /// Finds the download and applies the checks only the client can make.
    /// </summary>
    /// <param name="downloadId">The download id.</param>
    /// <param name="ignoredDownloads">Downloads to ignore from processing.</param>
    /// <returns>
    /// A <see cref="DecidedLookup"/> when the client already settled the outcome,
    /// or an <see cref="EvaluateLookup"/> when the queue rules still have to run.
    /// </returns>
    Task<QueueItemLookup> FindQueueItemAsync(string downloadId, IReadOnlyList<string> ignoredDownloads);
}
