using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Shared.Helpers;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;

public partial class RTorrentService
{
    /// <inheritdoc/>
    public async Task<List<ITorrentItemWrapper>> GetSeedingDownloads(bool includeTrackers)
    {
        var downloads = await _client.GetAllTorrentsAsync();

        var result = new List<ITorrentItemWrapper>();
        foreach (var torrent in downloads
            .Where(x => !string.IsNullOrEmpty(x.Hash))
            .Where(x => x.Complete == 1))
        {
            List<string> trackers = [];
            if (includeTrackers)
            {
                try
                {
                    trackers = await _client.GetTrackersAsync(torrent.Hash);
                }
                catch (RTorrentClientException exception) when (IsMissingTorrentFault(exception))
                {
                    _logger.LogDebug("skip | torrent no longer exists in the download client | {Name}", torrent.Name);
                    continue;
                }
            }

            result.Add(new RTorrentItemWrapper(torrent, trackers, _timeProvider, _downloadClientConfig.UseFloodTags));
        }

        return result;
    }

    /// <inheritdoc/>
    public async Task<List<IDownloadItem>> GetAllDownloadsLite()
    {
        List<RTorrentTorrent> downloads = await _client.GetAllTorrentsAsync();

        List<IDownloadItem> torrents = downloads
            .Where(x => !string.IsNullOrEmpty(x.Hash))
            .Select(IDownloadItem (x) => new RTorrentItemWrapper(x, null, _timeProvider, _downloadClientConfig.UseFloodTags))
            .ToList();

        ThrowIfTorrentListCollapsed(downloads.Count, torrents.Count);

        return torrents;
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<string>> GetClientClaimedPathsAsync(IReadOnlyList<IDownloadItem> downloads)
    {
        HashSet<string> claimed = new(StringComparer.OrdinalIgnoreCase);

        foreach (IDownloadItem torrent in downloads)
        {
            if (torrent is not RTorrentItemWrapper wrapper)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(wrapper.Info.BasePath))
            {
                claimed.Add(RemapAndTrim(wrapper.Info.BasePath));
            }

            if (!string.IsNullOrEmpty(wrapper.Info.Directory))
            {
                claimed.Add(RemapAndTrim(wrapper.Info.Directory));
            }
        }

        return Task.FromResult<IReadOnlyList<string>>(claimed.ToList());
    }

    /// <inheritdoc/>
    public override async Task DeleteDownload(IDownloadItem item, bool deleteSourceFiles)
    {
        string hash = item.DownloadId.ToUpperInvariant();

        if (!deleteSourceFiles)
        {
            await RunTorrentWriteAsync(hash, () => _client.DeleteTorrentAsync(hash));
            return;
        }

        if (string.IsNullOrEmpty(item.SavePath))
        {
            throw new IOException($"rTorrent reported no data path, cannot delete files | {item.Name}");
        }

        string savePath = PathHelper.NormalizeAndRemap(
            item.SavePath,
            _downloadClientConfig.DownloadDirectorySource,
            _downloadClientConfig.DownloadDirectoryTarget);

        // A refused path must not leave the torrent stopped.
        if (Path.Exists(savePath) && IsDeletionRefused(savePath, out _))
        {
            throw new IOException($"failed to delete rTorrent files | {item.Name}");
        }

        // rTorrent keeps files open while a torrent is active, so stop it before deleting them.
        await RunTorrentWriteAsync(hash, () => _client.StopTorrentAsync(hash));

        if (!TryDeleteFiles(savePath, failOnNotFound: false))
        {
            throw new IOException($"failed to delete rTorrent files | {item.Name}");
        }

        await RunTorrentWriteAsync(hash, () => _client.DeleteTorrentAsync(hash));
    }

    /// <inheritdoc/>
    /// <inheritdoc/>
    public async Task StopDownload(IDownloadItem item)
    {
        string hash = item.DownloadId.ToUpperInvariant();
        await RunTorrentWriteAsync(hash, () => _client.StopTorrentAsync(hash));
    }

    /// <summary>
    /// rTorrent doesn't have native category management. Labels are stored in d.custom1
    /// and are created implicitly when set. This is a no-op.
    /// </summary>
    /// <inheritdoc/>
    public Task CreateCategoryAsync(string name)
    {
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public async Task<IEnumerable<(string FilePath, HardLinkScanAction Action)>?> GetHardLinkScanItemsAsync(ITorrentItemWrapper torrent)
    {
        RTorrentItemWrapper rTorrent = (RTorrentItemWrapper)torrent;
        List<RTorrentFile> files;

        try
        {
            files = await _client.GetTorrentFilesAsync(rTorrent.DownloadId);
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "failed to find torrent files for {Name}", rTorrent.Name);
            return null;
        }

        List<(string FilePath, HardLinkScanAction Action)> scanItems = [];

        foreach (RTorrentFile file in files)
        {
            string filePath = PathHelper.NormalizeAndRemap(
                Path.Combine(rTorrent.Info.Directory ?? rTorrent.Info.BasePath ?? "", file.Path),
                _downloadClientConfig.DownloadDirectorySource,
                _downloadClientConfig.DownloadDirectoryTarget);

            scanItems.Add((filePath, file.Priority <= 0
                ? HardLinkScanAction.SkipUnwanted
                : HardLinkScanAction.CheckHardLinks));
        }

        return scanItems;
    }

    /// <inheritdoc/>
    public bool UsesFloodTags => _downloadClientConfig.UseFloodTags;

    /// <inheritdoc/>
    public async Task ChangeCategoryInClientAsync(ITorrentItemWrapper torrent, string targetCategory, bool useTag)
    {
        if (!_downloadClientConfig.UseFloodTags)
        {
            await RunTorrentWriteAsync(torrent.DownloadId, () => ChangeLabel(torrent.DownloadId, targetCategory));
            return;
        }

        string? label;
        try
        {
            label = await _client.GetLabelAsync(torrent.DownloadId);
        }
        catch (RTorrentClientException exception) when (IsMissingTorrentFault(exception))
        {
            throw new DownloadNotFoundException($"torrent no longer exists in the download client: {torrent.DownloadId}");
        }

        string? updatedLabel = FloodTags.Append(label, targetCategory);

        if (updatedLabel is not null)
        {
            await RunTorrentWriteAsync(torrent.DownloadId, () => ChangeLabel(torrent.DownloadId, updatedLabel));
        }

        // Later cleanup steps in this run reuse the wrapper, so it must hold the label now in the client.
        torrent.Category = updatedLabel ?? label;
    }

    private static bool IsMissingTorrentFault(RTorrentClientException exception)
    {
        return exception.Message.Contains("Could not find info-hash", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("Could not find torrent", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task RunTorrentWriteAsync(string hash, Func<Task> write)
    {
        try
        {
            await write();
        }
        catch (RTorrentClientException exception) when (IsMissingTorrentFault(exception))
        {
            throw new DownloadNotFoundException($"torrent no longer exists in the download client: {hash}");
        }
    }

    protected virtual async Task ChangeLabel(string hash, string newLabel)
    {
        await _client.SetLabelAsync(hash, newLabel);
    }
}
