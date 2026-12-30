using Cleanuparr.Domain.Entities;
using Cleanuparr.Infrastructure.Features.DownloadClient;

namespace Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;

/// <summary>
/// Handles downloads that have lost their hard links by moving them to a
/// dedicated category or tag so they can be cleaned up separately.
/// </summary>
public interface IUnlinkedDownloadsService
{
    /// <summary>
    /// Re-categorises downloads with no hard links according to the supplied
    /// configuration.
    /// </summary>
    Task ProcessAsync(IUnlinkedCapable downloadService, List<ITorrentItemWrapper> clientDownloads, CancellationToken cancellationToken = default);

    /// <summary>
    /// Re-categorises downloads with no hard links according to the supplied
    /// configuration.
    /// </summary>
    /// <param name="settings">The settings loaded for the client in this run.</param>
    Task ProcessAsync(IUnlinkedCapable downloadService, List<ITorrentItemWrapper> clientDownloads, DownloadCleanerClientSettingsSnapshot settings, CancellationToken cancellationToken = default);
}
