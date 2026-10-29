namespace Cleanuparr.Domain.Enums;

public static class AmuleDownloadStatusExtensions
{
    /// <summary>
    /// Reads an amuleapi status string. Text this build does not know becomes <see cref="AmuleDownloadStatus.Unknown"/>.
    /// </summary>
    public static AmuleDownloadStatus Parse(string? status) => status?.Trim().ToLowerInvariant() switch
    {
        "downloading" => AmuleDownloadStatus.Downloading,
        "waiting" => AmuleDownloadStatus.Waiting,
        "hashing" => AmuleDownloadStatus.Hashing,
        "allocating" => AmuleDownloadStatus.Allocating,
        "paused" => AmuleDownloadStatus.Paused,
        "stopped" => AmuleDownloadStatus.Stopped,
        "completing" => AmuleDownloadStatus.Completing,
        "completed" => AmuleDownloadStatus.Completed,
        "erroneous" => AmuleDownloadStatus.Erroneous,
        "insufficient_disk" => AmuleDownloadStatus.InsufficientDisk,
        _ => AmuleDownloadStatus.Unknown,
    };
}
