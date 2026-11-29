using Cleanuparr.Domain.Entities;

namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// Torrent clients that can stall while fetching metadata, before any content arrives.
/// </summary>
public interface IMetadataStallCapable : IDownloadService
{
    /// <summary>
    /// Whether the download is still fetching its metadata.
    /// </summary>
    /// <param name="torrent">The download to check.</param>
    bool IsMetadataDownloading(ITorrentItemWrapper torrent);
}
