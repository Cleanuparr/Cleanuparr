namespace Cleanuparr.Domain.Enums;

/// <summary>
/// Download status values reported by amuleapi.
/// </summary>
public enum AmuleDownloadStatus
{
    Unknown = 0,
    Downloading,
    Waiting,
    Hashing,
    Allocating,
    Paused,
    Stopped,
    Completing,
    Completed,
    Erroneous,
    InsufficientDisk,
}
