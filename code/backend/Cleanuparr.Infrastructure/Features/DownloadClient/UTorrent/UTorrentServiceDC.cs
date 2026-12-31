using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent.Extensions;
using Cleanuparr.Shared.Helpers;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;

public partial class UTorrentService
{
    /// <inheritdoc/>
    public async Task<List<ITorrentItemWrapper>> GetSeedingDownloads(bool includeTrackers)
    {
        var torrents = await _client.GetTorrentsAsync();
        var result = new List<ITorrentItemWrapper>();

        foreach (UTorrentItem torrent in torrents.Where(x => !string.IsNullOrEmpty(x.Hash) && x.IsSeeding()))
        {
            UTorrentProperties? properties = await _client.GetTorrentPropertiesAsync(torrent.Hash);

            if (properties is null)
            {
                _logger.LogDebug("skip | torrent no longer exists in the download client | {Name}", torrent.Name);
                continue;
            }

            result.Add(new UTorrentItemWrapper(torrent, properties, _timeProvider));
        }

        return result;
    }

    /// <inheritdoc/>
    public async Task<List<IDownloadItem>> GetAllDownloadsLite()
    {
        List<UTorrentItem> reported = await _client.GetTorrentsAsync();

        List<IDownloadItem> torrents = reported
            .Where(x => !string.IsNullOrEmpty(x.Hash))
            .Select(IDownloadItem (x) => new UTorrentItemWrapper(x, new UTorrentProperties(), _timeProvider))
            .ToList();

        ThrowIfTorrentListCollapsed(reported.Count, torrents.Count);

        return torrents;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyCollection<string>> GetRelativeFilePathsAsync(IDownloadItem item)
    {
        if (string.IsNullOrEmpty(item.DownloadId))
        {
            return [];
        }

        List<UTorrentFile>? files = await _client.GetTorrentFilesAsync(item.DownloadId);
        return files?.Select(f => f.Name).Where(name => !string.IsNullOrEmpty(name)).ToList() ?? [];
    }

    /// <inheritdoc/>
    public override async Task DeleteDownload(IDownloadItem item, bool deleteSourceFiles)
    {
        string hash = item.DownloadId.ToLowerInvariant();
        await _client.RemoveTorrentsAsync([hash], deleteSourceFiles);
        ClearTorrentList();
    }

    /// <inheritdoc/>
    public async Task StopDownload(IDownloadItem item)
    {
        string hash = item.DownloadId.ToLowerInvariant();
        await _client.StopTorrentsAsync([hash]);
        ClearTorrentList();
    }

    /// <inheritdoc cref="IErrorRecoveryCapable.ResumeDownload"/>
    public async Task ResumeDownload(IDownloadItem item)
    {
        string hash = item.DownloadId.ToLowerInvariant();
        await _client.StartTorrentsAsync([hash]);
        ClearTorrentList();
    }

    /// <inheritdoc/>
    public async Task CreateCategoryAsync(string name)
    {
        await Task.CompletedTask;
    }

    /// <inheritdoc/>
    public async Task<IEnumerable<(string FilePath, HardLinkScanAction Action)>?> GetHardLinkScanItemsAsync(ITorrentItemWrapper torrent)
    {
        UTorrentItemWrapper uTorrent = (UTorrentItemWrapper)torrent;
        List<UTorrentFile>? files = await _client.GetTorrentFilesAsync(uTorrent.DownloadId);

        if (files is null)
        {
            return null;
        }

        List<(string FilePath, HardLinkScanAction Action)> scanItems = [];

        foreach (UTorrentFile file in files)
        {
            string filePath = PathHelper.NormalizeAndRemap(
                Path.Combine(uTorrent.Info.SavePath, file.Name),
                _downloadClientConfig.DownloadDirectorySource,
                _downloadClientConfig.DownloadDirectoryTarget);

            scanItems.Add((filePath, file.Priority <= 0
                ? HardLinkScanAction.SkipUnwanted
                : HardLinkScanAction.CheckHardLinks));
        }

        return scanItems;
    }

    /// <inheritdoc/>
    public Task ChangeCategoryInClientAsync(ITorrentItemWrapper torrent, string targetCategory, bool useTag) =>
        ChangeLabel(torrent.DownloadId, targetCategory);

    protected virtual async Task ChangeLabel(string hash, string newLabel)
    {
        await _client.SetTorrentLabelAsync(hash, newLabel);
        ClearTorrentList();
    }
}
