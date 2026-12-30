using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Microsoft.EntityFrameworkCore;

namespace Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;

public static class DownloadCleanerClientSettings
{
    public static async Task<List<ISeedingRule>> GetSeedingRulesAsync(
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

    public static async Task<UnlinkedConfig?> GetEnabledUnlinkedConfigAsync(
        DataContext dataContext,
        Guid downloadClientConfigId,
        CancellationToken cancellationToken = default)
    {
        UnlinkedConfig? config = await dataContext.UnlinkedConfigs
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.DownloadClientConfigId == downloadClientConfigId, cancellationToken);

        return config is { Enabled: true } ? config : null;
    }

    public static async Task<DeadTorrentConfig?> GetEnabledDeadTorrentConfigAsync(
        DataContext dataContext,
        Guid downloadClientConfigId,
        CancellationToken cancellationToken = default)
    {
        DeadTorrentConfig? config = await dataContext.DeadTorrentConfigs
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.DownloadClientConfigId == downloadClientConfigId, cancellationToken);

        return config is { Enabled: true } ? config : null;
    }

    public static async Task<bool> HasEnabledSettingsAsync(
        DataContext dataContext,
        ISeedingCleanupCapable downloadService,
        CancellationToken cancellationToken = default)
    {
        DownloadClientConfig config = downloadService.ClientConfig;

        if ((await GetSeedingRulesAsync(dataContext, config, cancellationToken)).Count > 0)
        {
            return true;
        }

        if (downloadService is IUnlinkedCapable &&
            await GetEnabledUnlinkedConfigAsync(dataContext, config.Id, cancellationToken) is not null)
        {
            return true;
        }

        if (downloadService is IDeadTorrentCapable &&
            await GetEnabledDeadTorrentConfigAsync(dataContext, config.Id, cancellationToken) is not null)
        {
            return true;
        }

        return false;
    }
}
