using Cleanuparr.Infrastructure.Features.DownloadClient;

namespace Cleanuparr.Infrastructure.Services.Interfaces;

/// <summary>
/// Decides whether a queued download should be removed from its client.
/// </summary>
public interface IQueueCheckService
{
    /// <summary>
    /// Looks the download up in the client, then runs the queue rules when the client left them open.
    /// </summary>
    /// <param name="client">The download client to look in.</param>
    /// <param name="downloadId">The download id.</param>
    /// <param name="ignoredDownloads">Downloads to ignore from processing.</param>
    Task<DownloadCheckResult> CheckAsync(IQueueCheckCapable client, string downloadId, IReadOnlyList<string> ignoredDownloads);
}
