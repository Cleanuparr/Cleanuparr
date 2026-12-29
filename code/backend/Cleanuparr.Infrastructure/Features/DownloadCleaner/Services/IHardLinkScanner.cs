using Cleanuparr.Domain.Entities;
using Cleanuparr.Infrastructure.Features.DownloadClient;

namespace Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;

/// <summary>
/// Checks whether a download's files still have hardlinks.
/// </summary>
public interface IHardLinkScanner
{
    /// <summary>
    /// Stops at the first hardlink or unreadable file.
    /// </summary>
    /// <param name="downloadService">The client that lists the download's files.</param>
    /// <param name="torrent">The download to scan.</param>
    /// <param name="ignoreRootDirs">Whether links inside the ignored root directories are discounted.</param>
    /// <returns>Whether a hardlink was found, and whether a file could not be checked.</returns>
    Task<(bool HasHardlinks, bool HasErrors)> ScanForHardLinksAsync(
        IUnlinkedCapable downloadService,
        ITorrentItemWrapper torrent,
        bool ignoreRootDirs,
        CancellationToken cancellationToken = default);
}
