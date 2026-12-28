namespace Cleanuparr.Domain.Helpers;

/// <summary>
/// The canonical form of a torrent hash.
/// The *arr apps and the download clients disagree on casing.
/// Everything stored and compared is lowercase.
/// </summary>
public static class DownloadHash
{
    /// <summary>
    /// Returns the canonical, lowercase form of a hash.
    /// </summary>
    public static string Normalize(string value) => value.ToLowerInvariant();
}
