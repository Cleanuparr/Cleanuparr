using System.Linq;

namespace Cleanuparr.Domain.Enums;

public static class DownloadClientTypeNameExtensions
{
    private static readonly DownloadClientAuthField[] HttpAuthFields =
    [
        DownloadClientAuthField.HttpAuthUsername,
        DownloadClientAuthField.HttpAuthPassword,
    ];

    private static readonly Dictionary<DownloadClientTypeName, DownloadClientAuthField[]> AuthFields = new()
    {
        [DownloadClientTypeName.qBittorrent] =
        [
            DownloadClientAuthField.Username, DownloadClientAuthField.Password, DownloadClientAuthField.ApiKey,
            ..HttpAuthFields,
        ],
        [DownloadClientTypeName.Deluge] = [DownloadClientAuthField.Password, ..HttpAuthFields],
        [DownloadClientTypeName.Transmission] = [DownloadClientAuthField.Username, DownloadClientAuthField.Password],
        [DownloadClientTypeName.uTorrent] = [DownloadClientAuthField.Username, DownloadClientAuthField.Password],
        [DownloadClientTypeName.rTorrent] = [DownloadClientAuthField.Username, DownloadClientAuthField.Password],
        [DownloadClientTypeName.Sabnzbd] = [DownloadClientAuthField.ApiKey, ..HttpAuthFields],
        [DownloadClientTypeName.Amule] = [DownloadClientAuthField.Password],
    };

    /// <summary>
    /// Whether the client type accepts this credential field.
    /// </summary>
    public static bool SupportsAuthField(this DownloadClientTypeName typeName, DownloadClientAuthField field) =>
        AuthFields.TryGetValue(typeName, out var fields) && fields.Contains(field);

    /// <summary>
    /// Maps a client type name to its download protocol, so callers never pass this independently.
    /// </summary>
    public static DownloadClientType ClientType(this DownloadClientTypeName typeName) => typeName switch
    {
        DownloadClientTypeName.qBittorrent => DownloadClientType.Torrent,
        DownloadClientTypeName.Deluge => DownloadClientType.Torrent,
        DownloadClientTypeName.Transmission => DownloadClientType.Torrent,
        DownloadClientTypeName.uTorrent => DownloadClientType.Torrent,
        DownloadClientTypeName.rTorrent => DownloadClientType.Torrent,
        DownloadClientTypeName.Sabnzbd => DownloadClientType.Usenet,
        DownloadClientTypeName.Amule => DownloadClientType.Torrent,
        _ => throw new ArgumentOutOfRangeException(nameof(typeName), typeName, "Unknown download client type name"),
    };

    /// <summary>
    /// True when the field is the client's only credential, so leaving it blank means it cannot authenticate at all.
    /// Proxy credential fields don't count.
    /// </summary>
    public static bool RequiresAuthField(this DownloadClientTypeName typeName, DownloadClientAuthField field) =>
        AuthFields.TryGetValue(typeName, out var fields) &&
        fields.Where(f => f != DownloadClientAuthField.HttpAuthUsername && f != DownloadClientAuthField.HttpAuthPassword)
            .ToArray() is [var only] && only == field;

    /// <summary>
    /// True when the client type accepts an API key alongside a username or password, so the two must not be mixed.
    /// </summary>
    public static bool SupportsApiKeyAndCredentials(this DownloadClientTypeName typeName) =>
        typeName.SupportsAuthField(DownloadClientAuthField.ApiKey) &&
        (typeName.SupportsAuthField(DownloadClientAuthField.Username) || typeName.SupportsAuthField(DownloadClientAuthField.Password));

    /// <summary>
    /// True when the API key needs the Authorization header that HTTP auth also uses.
    /// SABnzbd sends its key as a query parameter.
    /// </summary>
    public static bool ApiKeyConflictsWithHttpAuth(this DownloadClientTypeName typeName) =>
        typeName == DownloadClientTypeName.qBittorrent;

    /// <summary>
    /// False when the client puts its own token in the Authorization header on every call, leaving no room for proxy auth.
    /// </summary>
    public static bool SupportsHttpAuth(this DownloadClientTypeName typeName) =>
        typeName != DownloadClientTypeName.Amule;

    /// <summary>
    /// True when Username/Password log into the client itself, so HTTP auth needs separate fields.
    /// </summary>
    public static bool UsesDedicatedHttpAuthFields(this DownloadClientTypeName typeName) =>
        typeName.SupportsAuthField(DownloadClientAuthField.HttpAuthUsername);

    private static readonly DownloadClientCapability[] BaseTorrentCapabilities =
    [
        DownloadClientCapability.QueueCheck,
        DownloadClientCapability.FileBlocking,
        DownloadClientCapability.OrphanClaims,
        DownloadClientCapability.SeedingCleanup,
        DownloadClientCapability.Unlinked,
        DownloadClientCapability.CategoryChange,
    ];

    private static readonly DownloadClientCapability[] UsenetCapabilities =
    [
        DownloadClientCapability.QueueCheck,
        DownloadClientCapability.FileBlocking,
        DownloadClientCapability.OrphanClaims,
    ];

    /// <summary>
    /// Every torrent client reports a seeder count and supports min-seeders filtering, except rTorrent.
    /// </summary>
    private static readonly DownloadClientCapability[] SeedersCapableTorrentCapabilities =
    [
        ..BaseTorrentCapabilities,
        DownloadClientCapability.SeedersFiltering,
        DownloadClientCapability.DeadTorrent,
    ];

    private static readonly Dictionary<DownloadClientTypeName, DownloadClientCapability[]> Capabilities = new()
    {
        [DownloadClientTypeName.qBittorrent] =
        [
            ..SeedersCapableTorrentCapabilities,
            DownloadClientCapability.TagFiltering,
            DownloadClientCapability.ErrorRecovery,
            DownloadClientCapability.IgnoreSeeders,
            DownloadClientCapability.Tagging,
            DownloadClientCapability.UnlinkedFilter,
            DownloadClientCapability.SeedingFilter,
            DownloadClientCapability.AltSpeedLimit,
            DownloadClientCapability.MetadataStall,
            DownloadClientCapability.FileListing,
        ],
        [DownloadClientTypeName.Deluge] =
        [
            ..SeedersCapableTorrentCapabilities,
            DownloadClientCapability.ErrorRecovery,
            DownloadClientCapability.FileListing,
        ],
        [DownloadClientTypeName.Transmission] =
        [
            ..SeedersCapableTorrentCapabilities,
            DownloadClientCapability.TagFiltering,
            DownloadClientCapability.ErrorRecovery,
            DownloadClientCapability.Tagging,
            DownloadClientCapability.UnlinkedFilter,
            DownloadClientCapability.AltSpeedLimit,
            DownloadClientCapability.FileListing,
        ],
        [DownloadClientTypeName.uTorrent] =
        [
            ..SeedersCapableTorrentCapabilities,
            DownloadClientCapability.ErrorRecovery,
            DownloadClientCapability.FileListing,
        ],
        [DownloadClientTypeName.rTorrent] = [..BaseTorrentCapabilities, DownloadClientCapability.FloodTags, DownloadClientCapability.ClientClaimedPaths],
        [DownloadClientTypeName.Sabnzbd] = [..UsenetCapabilities, DownloadClientCapability.ClientClaimedPaths],
        [DownloadClientTypeName.Amule] =
        [
            DownloadClientCapability.QueueCheck,
            DownloadClientCapability.FileBlocking,
            DownloadClientCapability.OrphanClaims,
            DownloadClientCapability.SeedingCleanup,
            DownloadClientCapability.ErrorRecovery,
            DownloadClientCapability.FileListing,
            DownloadClientCapability.ClientClaimedPaths,
        ],
    };

    /// <summary>
    /// Whether the client type's service implements the capability's <c>I*Capable</c> interface.
    /// </summary>
    public static bool SupportsCapability(this DownloadClientTypeName typeName, DownloadClientCapability capability) =>
        Capabilities.TryGetValue(typeName, out var capabilities) && capabilities.Contains(capability);
}
