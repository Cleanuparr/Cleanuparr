namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// One file of a download, as the file blocking scan sees it.
/// Deluge and rTorrent validate the bare filename but log the relative path.
/// </summary>
/// <param name="Index">The index the client uses to mark the file as skipped.</param>
/// <param name="ValidationName">The name checked against the blocklist.</param>
/// <param name="LogName">The name written to the log.</param>
/// <param name="Action">What the scan does with the file.</param>
public sealed record BlockableFile(int Index, string ValidationName, string LogName, FileBlockAction Action);
