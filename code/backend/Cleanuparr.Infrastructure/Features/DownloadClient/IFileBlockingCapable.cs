using Cleanuparr.Domain.Enums;

namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// Download clients that can block unwanted files from completing.
/// Implemented by every current client (torrent and usenet).
/// </summary>
public interface IFileBlockingCapable : IDownloadService
{
    /// <summary>
    /// Finds the download and applies the checks only the client can make.
    /// </summary>
    /// <param name="downloadId">The download id.</param>
    /// <param name="ignoredDownloads">Downloads to ignore from processing.</param>
    /// <returns>
    /// A <see cref="DecidedFileBlocking"/> when the client already settled the outcome,
    /// or a <see cref="ScanFileBlocking"/> when the files still have to be scanned.
    /// </returns>
    Task<FileBlockingLookup> FindForFileBlockingAsync(string downloadId, IReadOnlyList<string> ignoredDownloads);

    /// <summary>
    /// Lists the files of a found download.
    /// </summary>
    /// <param name="scan">The lookup this client returned.</param>
    /// <returns>The files, or null when there is nothing to scan.</returns>
    Task<IReadOnlyList<BlockableFile>?> GetBlockableFilesAsync(ScanFileBlocking scan);

    /// <summary>
    /// Marks the given files as skipped so the client no longer downloads them.
    /// </summary>
    /// <param name="scan">The lookup this client returned.</param>
    /// <param name="indices">The <see cref="BlockableFile.Index"/> of each file to skip.</param>
    /// <param name="reason">Why the download is being removed, or <see cref="DeleteReason.None"/> when it stays.</param>
    Task MarkFilesAsSkippedAsync(ScanFileBlocking scan, IReadOnlyList<int> indices, DeleteReason reason);
}
