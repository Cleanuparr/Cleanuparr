using Cleanuparr.Domain.Entities;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;

namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// Seeding clients that pick the downloads to clean with their own filter instead of the default category match.
/// </summary>
public interface ISeedingFilterCapable : ISeedingCleanupCapable
{
    /// <summary>
    /// Filters downloads that should be cleaned.
    /// </summary>
    /// <param name="downloads">The downloads to filter.</param>
    /// <param name="seedingRules">The seeding rules by which to filter the downloads.</param>
    /// <returns>A list of downloads for the provided categories.</returns>
    List<ITorrentItemWrapper>? FilterDownloadsToBeCleaned(List<ITorrentItemWrapper>? downloads, List<ISeedingRule> seedingRules);
}
