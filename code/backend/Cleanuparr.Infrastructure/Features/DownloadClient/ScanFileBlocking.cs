namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// The client found the download and left the file scan to the caller.
/// A client that needs state between its file calls derives from this record.
/// </summary>
/// <param name="Result">The result with the lookup facts set.</param>
/// <param name="DownloadId">The id the client uses for the download.</param>
/// <param name="Name">The download name.</param>
public record ScanFileBlocking(BlockFilesResult Result, string DownloadId, string Name) : FileBlockingLookup(Result);
