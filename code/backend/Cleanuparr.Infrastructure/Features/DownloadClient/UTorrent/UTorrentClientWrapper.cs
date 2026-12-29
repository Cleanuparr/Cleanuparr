using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Infrastructure.Interceptors;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;

public sealed class UTorrentClientWrapper : IUTorrentClientWrapper
{
    private readonly UTorrentClient _client;

    public UTorrentClientWrapper(UTorrentClient client)
    {
        _client = client;
    }

    public Task<bool> LoginAsync()
        => _client.LoginAsync();

    public Task TestConnectionAsync()
        => _client.TestConnectionAsync();

    public Task<List<UTorrentItem>> GetTorrentsAsync()
        => _client.GetTorrentsAsync();

    public Task<List<UTorrentFile>?> GetTorrentFilesAsync(string hash)
        => _client.GetTorrentFilesAsync(hash);

    public Task<UTorrentProperties?> GetTorrentPropertiesAsync(string hash)
        => _client.GetTorrentPropertiesAsync(hash);

    public Task<List<string>> GetLabelsAsync()
        => _client.GetLabelsAsync();

    public Task SetTorrentLabelAsync(string hash, string label)
    {
        DryRunGuard.ThrowIfDryRun();
        return _client.SetTorrentLabelAsync(hash, label);
    }

    public Task SetFilesPriorityAsync(string hash, List<int> fileIndexes, int priority)
    {
        DryRunGuard.ThrowIfDryRun();
        return _client.SetFilesPriorityAsync(hash, fileIndexes, priority);
    }

    public Task RemoveTorrentsAsync(List<string> hashes, bool deleteData)
    {
        DryRunGuard.ThrowIfDryRun();
        return _client.RemoveTorrentsAsync(hashes, deleteData);
    }

    public Task StopTorrentsAsync(List<string> hashes)
    {
        DryRunGuard.ThrowIfDryRun();
        return _client.StopTorrentsAsync(hashes);
    }

    public Task StartTorrentsAsync(List<string> hashes)
    {
        DryRunGuard.ThrowIfDryRun();
        return _client.StartTorrentsAsync(hashes);
    }
}
