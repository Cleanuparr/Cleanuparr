namespace Cleanuparr.Domain.Enums;

/// <summary>
/// A capability a download client service may implement, mirrored by one of the
/// <c>I*Capable</c> interfaces under <c>Infrastructure/Features/DownloadClient</c>.
/// </summary>
public enum DownloadClientCapability
{
    /// <summary>
    /// Can report whether an *arr queue item should be removed. Backs <c>IQueueCheckCapable</c>.
    /// </summary>
    QueueCheck,

    /// <summary>
    /// Can block unwanted files from completing. Backs <c>IFileBlockingCapable</c>.
    /// </summary>
    FileBlocking,

    /// <summary>
    /// Can report the on-disk paths its downloads claim. Backs <c>IOrphanClaimsCapable</c>.
    /// </summary>
    OrphanClaims,

    /// <summary>
    /// Downloads seed, so seeding rules apply. Backs <c>ISeedingCleanupCapable</c>.
    /// </summary>
    SeedingCleanup,

    /// <summary>
    /// Files can be checked for hardlinks, so unlinked downloads can be moved. Backs <c>IUnlinkedCapable</c>.
    /// </summary>
    Unlinked,

    /// <summary>
    /// Seeding rules can filter by tag/label. Backs <c>ITagFilterable</c> on the client's seeding rule type.
    /// </summary>
    TagFiltering,

    /// <summary>
    /// Seeding rules can filter by minimum seeders. Backs <c>ISeedersFilterable</c> on the client's seeding rule type.
    /// </summary>
    SeedersFiltering,

    /// <summary>
    /// Reports a seeder count, so dead-torrent detection applies. Backs <c>IDeadTorrentCapable</c>.
    /// </summary>
    DeadTorrent,

    /// <summary>
    /// Dead-torrent detection can ignore the seeder count and rely on tracker status alone. Backs <c>IIgnoreSeedersCapable</c>.
    /// </summary>
    IgnoreSeeders,

    /// <summary>
    /// Reports an error state and can resume a download. Backs <c>IErrorRecoveryCapable</c>.
    /// </summary>
    ErrorRecovery,

    /// <summary>
    /// Can move a download to another category. Backs <c>ICategoryChangeCapable</c>.
    /// </summary>
    CategoryChange,

    /// <summary>
    /// Can add a tag instead of changing the category. Backs <c>ITaggingCapable</c>.
    /// </summary>
    Tagging,

    /// <summary>
    /// Flood tags setting makes every category change add a tag. Backs <c>IFloodTagsCapable</c>.
    /// </summary>
    FloodTags,

    /// <summary>
    /// Picks the downloads to scan for hardlinks with its own filter. Backs <c>IUnlinkedFilterCapable</c>.
    /// </summary>
    UnlinkedFilter,

    /// <summary>
    /// Picks the downloads to clean with its own seeding filter. Backs <c>ISeedingFilterCapable</c>.
    /// </summary>
    SeedingFilter,

    /// <summary>
    /// Reports whether its alternative speed limits are active. Backs <c>IAltSpeedLimitCapable</c>.
    /// </summary>
    AltSpeedLimit,

    /// <summary>
    /// Can stall while fetching metadata, before any content arrives. Backs <c>IMetadataStallCapable</c>.
    /// </summary>
    MetadataStall,

    /// <summary>
    /// Can list the files of a download. Backs <c>IFileListingCapable</c>.
    /// </summary>
    FileListing,

    /// <summary>
    /// Claims on-disk paths of its own beyond the file listing. Backs <c>IClientClaimedPathsCapable</c>.
    /// </summary>
    ClientClaimedPaths,
}
