using Cleanuparr.Domain.Entities;

namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// Download clients whose downloads seed, and so can be evaluated against seeding rules and moved on dead-torrent detection.
/// Implemented by the torrent clients only; usenet downloads never seed.
/// </summary>
public interface ISeedingCleanupCapable : IDownloadService
{
    /// <summary>
    /// Fetches all seeding downloads.
    /// </summary>
    /// <param name="includeTrackers">Whether the caller needs the trackers of each download.</param>
    /// <returns>A list of downloads that are seeding.</returns>
    Task<List<ITorrentItemWrapper>> GetSeedingDownloads(bool includeTrackers);

    /// <summary>
    /// Stops a download, leaving it in the client.
    /// </summary>
    /// <param name="item">The download item.</param>
    Task StopDownload(IDownloadItem item);
}
