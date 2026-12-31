using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;

namespace Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;

/// <summary>
/// The Download Cleaner settings loaded for one download client in a run
/// </summary>
public sealed class DownloadCleanerClientSettingsSnapshot
{
    /// <summary>
    /// The seeding rules of the client
    /// </summary>
    public List<ISeedingRule> SeedingRules { get; }

    /// <summary>
    /// The enabled unlinked downloads settings, null when missing or disabled
    /// </summary>
    public UnlinkedConfig? UnlinkedConfig { get; }

    /// <summary>
    /// The enabled dead torrent settings, null when missing or disabled
    /// </summary>
    public DeadTorrentConfig? DeadTorrentConfig { get; }

    /// <summary>
    /// Creates the settings snapshot of one download client
    /// </summary>
    public DownloadCleanerClientSettingsSnapshot(
        List<ISeedingRule> seedingRules,
        UnlinkedConfig? unlinkedConfig,
        DeadTorrentConfig? deadTorrentConfig)
    {
        SeedingRules = seedingRules;
        UnlinkedConfig = unlinkedConfig;
        DeadTorrentConfig = deadTorrentConfig;
    }

    /// <summary>
    /// Whether any enabled setting needs the list of seeding downloads
    /// </summary>
    public bool HasEnabledSettings =>
        SeedingRules.Count > 0
        || UnlinkedConfig is not null
        || DeadTorrentConfig is not null;

    /// <summary>
    /// Whether the run needs the tracker list of the client's downloads
    /// </summary>
    /// <param name="hasIgnoredDownloads">Whether the run has any ignored download entries.</param>
    public bool NeedsTrackers(bool hasIgnoredDownloads)
    {
        return hasIgnoredDownloads
            || DeadTorrentConfig is not null
            || SeedingRules.Any(rule => rule.TrackerPatterns.Count > 0);
    }
}
