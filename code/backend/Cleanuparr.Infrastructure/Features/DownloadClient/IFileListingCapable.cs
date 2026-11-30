using Cleanuparr.Domain.Entities;

namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// Download clients that can list the files of a single download, so orphaned-files cleanup claims each top-level entry.
/// </summary>
public interface IFileListingCapable : IDownloadService
{
    /// <summary>
    /// Lists the files of a download as paths relative to its save path.
    /// </summary>
    /// <param name="item">The download to list.</param>
    /// <returns>The relative file paths, empty when the client reports none.</returns>
    Task<IReadOnlyCollection<string>> GetRelativeFilePathsAsync(IDownloadItem item);
}
