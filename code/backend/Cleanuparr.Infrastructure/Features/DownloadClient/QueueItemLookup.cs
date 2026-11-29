namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// The outcome of looking up a download for the queue check.
/// </summary>
/// <param name="Result">The check result the client filled in while looking.</param>
public abstract record QueueItemLookup(DownloadCheckResult Result);
