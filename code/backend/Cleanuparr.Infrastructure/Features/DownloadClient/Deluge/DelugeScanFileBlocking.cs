namespace Cleanuparr.Infrastructure.Features.DownloadClient.Deluge;

/// <summary>
/// Carries the priority of every file, because Deluge's priority call takes the full per-file vector.
/// </summary>
/// <param name="Result">The result with the lookup facts set.</param>
/// <param name="DownloadId">The id the client uses for the download.</param>
/// <param name="Name">The download name.</param>
public sealed record DelugeScanFileBlocking(BlockFilesResult Result, string DownloadId, string Name)
    : ScanFileBlocking(Result, DownloadId, Name)
{
    /// <summary>
    /// The original priority of each file by index, filled when the files are listed.
    /// </summary>
    public Dictionary<int, int> OriginalPriorities { get; } = [];
}
