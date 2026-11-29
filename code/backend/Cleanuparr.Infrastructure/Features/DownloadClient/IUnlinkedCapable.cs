using Cleanuparr.Domain.Entities;

namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// Download clients whose files can be checked for hardlinks, so unlinked downloads can be moved to a target category.
/// Implemented by the torrent clients only; the *arrs move (never hardlink) usenet downloads on import.
/// </summary>
public interface IUnlinkedCapable : ICategoryChangeCapable
{
    /// <summary>
    /// Maps a torrent's files to (path, <see cref="HardLinkScanAction"/>) pairs.
    /// Returns null to skip the torrent, such as when its files can't be read.
    /// </summary>
    /// <param name="torrent">The torrent to scan.</param>
    Task<IEnumerable<(string FilePath, HardLinkScanAction Action)>?> GetHardLinkScanItemsAsync(ITorrentItemWrapper torrent);
}
