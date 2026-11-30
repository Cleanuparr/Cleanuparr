using Transmission.API.RPC.Entity;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.Transmission;

/// <summary>
/// Carries the torrent, which already holds the file list and stats.
/// </summary>
/// <param name="Result">The result with the lookup facts set.</param>
/// <param name="DownloadId">The id the client uses for the download.</param>
/// <param name="Name">The download name.</param>
/// <param name="Download">The torrent the client found.</param>
public sealed record TransmissionScanFileBlocking(BlockFilesResult Result, string DownloadId, string Name, TorrentInfo Download)
    : ScanFileBlocking(Result, DownloadId, Name);
