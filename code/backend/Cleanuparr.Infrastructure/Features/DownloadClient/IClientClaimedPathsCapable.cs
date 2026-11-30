using Cleanuparr.Domain.Entities;

namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// Download clients that claim on-disk paths of their own, on top of or instead of the save path and file listing claims.
/// </summary>
public interface IClientClaimedPathsCapable : IDownloadService
{
    /// <summary>
    /// Resolves the client-specific on-disk paths claimed by the given downloads.
    /// </summary>
    /// <param name="downloads">The downloads reported by the client.</param>
    /// <returns>The remapped paths claimed by the client.</returns>
    Task<IReadOnlyList<string>> GetClientClaimedPathsAsync(IReadOnlyList<IDownloadItem> downloads);
}
