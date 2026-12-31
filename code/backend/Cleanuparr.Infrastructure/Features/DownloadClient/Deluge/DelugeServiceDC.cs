using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.Deluge.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Extensions;
using Cleanuparr.Shared.Helpers;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.Deluge;

public partial class DelugeService
{
    /// <inheritdoc/>
    public async Task<List<ITorrentItemWrapper>> GetSeedingDownloads(bool includeTrackers)
    {
        var downloads = await _client.GetStatusForAllTorrents();
        if (downloads is null)
        {
            return [];
        }

        return downloads
            .Where(x => !string.IsNullOrEmpty(x.Hash))
            .Where(x => x.State is DelugeState.Seeding || x is { IsFinished: true, State: DelugeState.Paused or DelugeState.Queued })
            .Select(ITorrentItemWrapper (x) => new DelugeItemWrapper(x))
            .ToList();
    }

    /// <inheritdoc/>
    public async Task<List<IDownloadItem>> GetAllDownloadsLite()
    {
        List<DownloadStatus>? downloads = await _client.GetStatusForAllTorrents();
        if (downloads is null)
        {
            throw new DelugeClientException("Deluge returned no torrent status");
        }

        List<IDownloadItem> torrents = downloads
            .Where(x => !string.IsNullOrEmpty(x.Hash))
            .Select(IDownloadItem (x) => new DelugeItemWrapper(x))
            .ToList();

        ThrowIfTorrentListCollapsed(downloads.Count, torrents.Count);

        return torrents;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyCollection<string>> GetRelativeFilePathsAsync(IDownloadItem item)
    {
        if (string.IsNullOrEmpty(item.DownloadId))
        {
            return [];
        }

        DelugeContents? contents = await _client.GetTorrentFiles(item.DownloadId);
        List<string> relativePaths = [];
        ProcessFiles(contents?.Contents, (_, file) =>
        {
            if (!string.IsNullOrEmpty(file.Path))
            {
                relativePaths.Add(file.Path);
            }
        });
        return relativePaths;
    }

    /// <inheritdoc/>
    public override async Task DeleteDownload(IDownloadItem item, bool deleteSourceFiles)
    {
        string hash = item.DownloadId.ToLowerInvariant();

        await RunTorrentWriteAsync(hash, () => _client.DeleteTorrents([hash], deleteSourceFiles));
    }

    /// <inheritdoc/>
    public async Task StopDownload(IDownloadItem item)
    {
        string hash = item.DownloadId.ToLowerInvariant();

        await RunTorrentWriteAsync(hash, () => _client.PauseTorrents([hash]));
    }

    /// <inheritdoc cref="IErrorRecoveryCapable.ResumeDownload"/>
    public async Task ResumeDownload(IDownloadItem item)
    {
        string hash = item.DownloadId.ToLowerInvariant();

        await _client.ResumeTorrents([hash]);
    }

    /// <inheritdoc/>
    public async Task CreateCategoryAsync(string name)
    {
        IReadOnlyList<string> existingLabels = await _client.GetLabels();

        if (existingLabels.Contains(name, StringComparer.InvariantCultureIgnoreCase))
        {
            return;
        }

        _logger.LogDebug("Creating category {name}", name);

        await _dryRunInterceptor.InterceptAsync(() => CreateLabel(name));
    }

    /// <inheritdoc/>
    public async Task<IEnumerable<(string FilePath, HardLinkScanAction Action)>?> GetHardLinkScanItemsAsync(ITorrentItemWrapper torrent)
    {
        DelugeItemWrapper delugeTorrent = (DelugeItemWrapper)torrent;
        DelugeContents? contents;

        try
        {
            contents = await _client.GetTorrentFiles(delugeTorrent.DownloadId);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "failed to find torrent files for {Name}", delugeTorrent.Name);
            return null;
        }

        List<(string FilePath, HardLinkScanAction Action)> scanItems = [];

        ProcessFiles(contents?.Contents, (_, file) =>
        {
            string filePath = PathHelper.NormalizeAndRemap(
                Path.Combine(delugeTorrent.Info.DownloadLocation, file.Path),
                _downloadClientConfig.DownloadDirectorySource,
                _downloadClientConfig.DownloadDirectoryTarget);

            HardLinkScanAction action = file.Priority <= 0
                ? HardLinkScanAction.SkipUnwanted
                : HardLinkScanAction.CheckHardLinks;

            scanItems.Add((filePath, action));
        });

        return scanItems;
    }

    /// <inheritdoc/>
    public Task ChangeCategoryInClientAsync(ITorrentItemWrapper torrent, string targetCategory, bool useTag) =>
        RunTorrentWriteAsync(torrent.DownloadId, () => ChangeLabel(torrent.DownloadId, targetCategory));

    protected async Task CreateLabel(string name)
    {
        await _client.CreateLabel(name);
    }

    protected virtual async Task ChangeLabel(string hash, string newLabel)
    {
        await _client.SetTorrentLabel(hash, newLabel);
    }

    private static bool IsMissingTorrentError(DelugeClientException exception, string hash)
    {
        string message = exception.Message;

        return message.Contains($"torrent_id {hash} not in session.", StringComparison.Ordinal)
            || message.Contains($"KeyError: '{hash}'", StringComparison.Ordinal)
            || message.Contains("Exception: Unknown Torrent", StringComparison.Ordinal);
    }

    private static async Task RunTorrentWriteAsync(string hash, Func<Task> write)
    {
        try
        {
            await write();
        }
        catch (DelugeClientException exception) when (IsMissingTorrentError(exception, hash))
        {
            throw new DownloadNotFoundException($"torrent no longer exists in the download client: {hash}");
        }
    }
}
