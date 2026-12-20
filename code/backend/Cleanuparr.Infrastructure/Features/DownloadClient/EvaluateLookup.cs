using Cleanuparr.Domain.Entities;

namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// The client found the download and left the queue rules to the caller.
/// </summary>
/// <param name="Result">The check result with the lookup facts set.</param>
/// <param name="Torrent">The download the rules run on.</param>
public sealed record EvaluateLookup(DownloadCheckResult Result, ITorrentItemWrapper Torrent) : QueueItemLookup(Result);
