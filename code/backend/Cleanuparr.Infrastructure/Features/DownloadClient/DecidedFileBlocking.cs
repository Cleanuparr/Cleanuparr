namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// The client settled the outcome: not found, ignored, or nothing to scan.
/// </summary>
/// <param name="Result">The final result.</param>
public sealed record DecidedFileBlocking(BlockFilesResult Result) : FileBlockingLookup(Result);
