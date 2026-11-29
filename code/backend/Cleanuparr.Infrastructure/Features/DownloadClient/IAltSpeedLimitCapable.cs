namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// Torrent clients that report whether their alternative speed limits are active.
/// </summary>
public interface IAltSpeedLimitCapable : IDownloadService
{
    /// <summary>
    /// Whether the alternative speed limits are currently active.
    /// The client caches the answer for the lifetime of its instance.
    /// </summary>
    Task<bool> IsAltSpeedLimitActiveAsync();
}
