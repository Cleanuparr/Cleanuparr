namespace Cleanuparr.Domain.Enums;

public enum DownloadClientTypeName
{
    qBittorrent,
    Deluge,
    Transmission,
    uTorrent,
    rTorrent,
    Sabnzbd,
    Amule,

    /// <summary>
    /// Text this build does not know.
    /// </summary>
    Unknown = EnumSentinel.UnknownValue,
}
