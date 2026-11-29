using Cleanuparr.Domain.Entities;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;

namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// Unlinked clients that pick the downloads to scan with their own filter instead of the default category match.
/// </summary>
public interface IUnlinkedFilterCapable : IUnlinkedCapable
{
    /// <summary>
    /// Filters downloads that should have their category changed.
    /// </summary>
    /// <param name="downloads">The downloads to filter.</param>
    /// <param name="unlinkedConfig">The unlinked config for this download client.</param>
    /// <returns>A list of downloads for the provided categories.</returns>
    List<ITorrentItemWrapper>? FilterDownloadsToChangeCategory(List<ITorrentItemWrapper>? downloads, UnlinkedConfig unlinkedConfig);
}
