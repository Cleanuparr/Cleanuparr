namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// Dead-torrent clients whose detection can skip the seeder count and rely on tracker status alone.
/// </summary>
public interface IIgnoreSeedersCapable : IDeadTorrentCapable
{
}
