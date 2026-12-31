using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Microsoft.EntityFrameworkCore;

namespace Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;

/// <summary>
/// Reads the Download Cleaner settings of a single download client
/// </summary>
public static class DownloadCleanerClientSettings
{
    /// <summary>
    /// Gets the seeding rules of the client, empty for client types without rules
    /// </summary>
    private static async Task<List<ISeedingRule>> GetSeedingRulesAsync(
        DataContext dataContext,
        DownloadClientConfig config,
        CancellationToken cancellationToken = default)
    {
        return config.TypeName switch
        {
            DownloadClientTypeName.qBittorrent => (await dataContext.QBitSeedingRules
                .Where(r => r.DownloadClientConfigId == config.Id).AsNoTracking().ToListAsync(cancellationToken)).Cast<ISeedingRule>().ToList(),
            DownloadClientTypeName.Deluge => (await dataContext.DelugeSeedingRules
                .Where(r => r.DownloadClientConfigId == config.Id).AsNoTracking().ToListAsync(cancellationToken)).Cast<ISeedingRule>().ToList(),
            DownloadClientTypeName.Transmission => (await dataContext.TransmissionSeedingRules
                .Where(r => r.DownloadClientConfigId == config.Id).AsNoTracking().ToListAsync(cancellationToken)).Cast<ISeedingRule>().ToList(),
            DownloadClientTypeName.uTorrent => (await dataContext.UTorrentSeedingRules
                .Where(r => r.DownloadClientConfigId == config.Id).AsNoTracking().ToListAsync(cancellationToken)).Cast<ISeedingRule>().ToList(),
            DownloadClientTypeName.rTorrent => (await dataContext.RTorrentSeedingRules
                .Where(r => r.DownloadClientConfigId == config.Id).AsNoTracking().ToListAsync(cancellationToken)).Cast<ISeedingRule>().ToList(),
            DownloadClientTypeName.Amule => (await dataContext.AmuleSeedingRules
                .Where(r => r.DownloadClientConfigId == config.Id).AsNoTracking().ToListAsync(cancellationToken)).Cast<ISeedingRule>().ToList(),
            _ => []
        };
    }

    /// <summary>
    /// Gets the unlinked downloads settings, null when missing or disabled
    /// </summary>
    private static async Task<UnlinkedConfig?> GetEnabledUnlinkedConfigAsync(
        DataContext dataContext,
        Guid downloadClientConfigId,
        CancellationToken cancellationToken = default)
    {
        UnlinkedConfig? config = await dataContext.UnlinkedConfigs
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.DownloadClientConfigId == downloadClientConfigId, cancellationToken);

        return config is { Enabled: true } ? config : null;
    }

    /// <summary>
    /// Gets the dead torrent settings, null when missing or disabled
    /// </summary>
    private static async Task<DeadTorrentConfig?> GetEnabledDeadTorrentConfigAsync(
        DataContext dataContext,
        Guid downloadClientConfigId,
        CancellationToken cancellationToken = default)
    {
        DeadTorrentConfig? config = await dataContext.DeadTorrentConfigs
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.DownloadClientConfigId == downloadClientConfigId, cancellationToken);

        return config is { Enabled: true } ? config : null;
    }

    /// <summary>
    /// Reads the settings of a single download client for a run
    /// </summary>
    public static async Task<DownloadCleanerClientSettingsSnapshot> LoadAsync(
        DataContext dataContext,
        ISeedingCleanupCapable downloadService,
        CancellationToken cancellationToken = default)
    {
        DownloadClientConfig config = downloadService.ClientConfig;
        List<ISeedingRule> seedingRules = await GetSeedingRulesAsync(dataContext, config, cancellationToken);
        UnlinkedConfig? unlinkedConfig = downloadService is IUnlinkedCapable
            ? await GetEnabledUnlinkedConfigAsync(dataContext, config.Id, cancellationToken)
            : null;
        DeadTorrentConfig? deadTorrentConfig = downloadService is IDeadTorrentCapable
            ? await GetEnabledDeadTorrentConfigAsync(dataContext, config.Id, cancellationToken)
            : null;

        return new DownloadCleanerClientSettingsSnapshot(seedingRules, unlinkedConfig, deadTorrentConfig);
    }
}
