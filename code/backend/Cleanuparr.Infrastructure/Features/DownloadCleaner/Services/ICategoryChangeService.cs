using Cleanuparr.Domain.Entities;
using Cleanuparr.Infrastructure.Features.DownloadClient;

namespace Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;

/// <summary>
/// Moves a torrent to another category or tag, and records the change.
/// </summary>
public interface ICategoryChangeService
{
    /// <summary>
    /// Moves a single torrent to the target category, or adds it as a tag/label when <paramref name="useTag"/> is set.
    /// </summary>
    /// <param name="downloadService">Download-client service for the torrent's client.</param>
    /// <param name="torrent">The torrent to move.</param>
    /// <param name="targetCategory">The target category/tag.</param>
    /// <param name="useTag">When true, add a tag/label instead of changing the category (qBittorrent and Transmission). rTorrent with Flood tags always adds a tag.</param>
    /// <returns>True when the move was resolved as a tag, false when resolved as a category change. Dry run returns the same value without touching the client.</returns>
    Task<bool> ChangeCategoryAsync(ICategoryChangeCapable downloadService, ITorrentItemWrapper torrent, string targetCategory, bool useTag);
}
