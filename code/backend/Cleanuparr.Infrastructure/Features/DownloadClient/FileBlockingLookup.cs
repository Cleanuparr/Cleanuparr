namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// The outcome of looking up a download for file blocking.
/// </summary>
/// <param name="Result">The result the client filled in while looking.</param>
public abstract record FileBlockingLookup(BlockFilesResult Result);
