namespace Cleanuparr.Infrastructure.Features.DownloadClient.Sabnzbd;

/// <summary>
/// Carries the output files found on disk, which are deleted when blocked.
/// </summary>
/// <param name="Result">The result with the lookup facts set.</param>
/// <param name="DownloadId">The id the client uses for the download.</param>
/// <param name="Name">The download name.</param>
/// <param name="Files">The paths of the job's output files.</param>
public sealed record SabnzbdScanFileBlocking(BlockFilesResult Result, string DownloadId, string Name, string[] Files)
    : ScanFileBlocking(Result, DownloadId, Name);
