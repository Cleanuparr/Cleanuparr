using Cleanuparr.Domain.Entities.LazyLibrarian;
using Cleanuparr.Persistence.Models.Configuration.Arr;

namespace Cleanuparr.Infrastructure.Features.LazyLibrarian;

public interface ILazyLibrarianService
{
    /// <summary>
    /// The snatched rows Cleanuparr can act on.
    /// Magazines and comics are excluded because the book commands reject their ids.
    /// </summary>
    Task<IReadOnlyList<LazyLibrarianQueueItem>> GetQueueAsync(ArrInstance instance, CancellationToken cancellationToken = default);

    /// <summary>
    /// Every snatched torrent hash, including magazines and comics.
    /// The Download Cleaner uses this to leave anything LazyLibrarian owns alone.
    /// </summary>
    Task<IReadOnlyList<string>> GetClaimedHashesAsync(ArrInstance instance, CancellationToken cancellationToken = default);

    /// <summary>
    /// LazyLibrarian marks the row aborted when the client no longer holds the download.
    /// Nothing else clears a snatch through the API.
    /// </summary>
    Task<LazyLibrarianDownloadProgress?> GetDownloadProgressAsync(ArrInstance instance, LazyLibrarianQueueItem item);

    /// <summary>
    /// Sets the book back to wanted.
    /// The audio status is separate from the ebook status.
    /// </summary>
    /// <returns>True when every reset request was sent.</returns>
    Task<bool> ResetItemAsync(ArrInstance instance, LazyLibrarianQueueItem item);

    Task TriggerSearchAsync(ArrInstance instance, LazyLibrarianQueueItem item);

    Task HealthCheckAsync(ArrInstance instance);
}
