namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// The client settled the outcome: not found, ignored, or a client fact already says to remove it.
/// </summary>
/// <param name="Result">The final check result.</param>
public sealed record DecidedLookup(DownloadCheckResult Result) : QueueItemLookup(Result);
