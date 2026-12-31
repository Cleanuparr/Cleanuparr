using System.Net;
using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Cleanuparr.Shared.Helpers;
using Microsoft.Extensions.Logging;
using QBittorrent.Client;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;

public partial class QBitService
{
    /// <inheritdoc/>
    public async Task<List<ITorrentItemWrapper>> GetSeedingDownloads(bool includeTrackers)
    {
        var torrentList = await _client.GetTorrentListAsync(new TorrentListQuery { Filter = TorrentListFilter.Completed });
        if (torrentList is null)
        {
            return [];
        }

        _confirmTorrentExistence = !includeTrackers;

        var result = new List<ITorrentItemWrapper>();
        foreach (var torrent in torrentList.Where(x => !string.IsNullOrEmpty(x.Hash)))
        {
            IReadOnlyList<TorrentTracker>? trackers = includeTrackers
                ? await GetTrackersAsync(torrent.Hash)
                : [];
            bool? isPrivate = await GetIsPrivateAsync(torrent);

            if (trackers is null || isPrivate is null)
            {
                _logger.LogDebug("skip | torrent no longer exists in the download client | {Name}", torrent.Name);
                continue;
            }

            result.Add(new QBitItemWrapper(torrent, trackers, isPrivate.Value));
        }

        return result;
    }

    /// <inheritdoc/>
    public async Task<List<IDownloadItem>> GetAllDownloadsLite()
    {
        IReadOnlyList<TorrentInfo>? torrentList = await _client.GetTorrentListAsync(new TorrentListQuery());
        if (torrentList is null)
        {
            throw new InvalidOperationException("qBittorrent returned no torrent list");
        }

        List<IDownloadItem> torrents = torrentList
            .Where(x => !string.IsNullOrEmpty(x.Hash))
            .Select(IDownloadItem (t) => new QBitItemWrapper(t, [], false))
            .ToList();

        ThrowIfTorrentListCollapsed(torrentList.Count, torrents.Count);

        return torrents;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyCollection<string>> GetRelativeFilePathsAsync(IDownloadItem item)
    {
        if (string.IsNullOrEmpty(item.DownloadId))
        {
            return [];
        }

        IReadOnlyList<TorrentContent>? files = await _client.GetTorrentContentsAsync(item.DownloadId);
        return files?.Select(f => f.Name).Where(name => !string.IsNullOrEmpty(name)).ToList() ?? [];
    }

    /// <inheritdoc/>
    public List<ITorrentItemWrapper>? FilterDownloadsToBeCleaned(List<ITorrentItemWrapper>? downloads, List<ISeedingRule> seedingRules) =>
        downloads
            ?.Where(x => !string.IsNullOrEmpty(x.DownloadId))
            .Where(x => seedingRules.Any(rule => rule.Categories.Any(cat => cat.Equals(x.Category, StringComparison.OrdinalIgnoreCase))))
            .ToList();

    /// <inheritdoc/>
    public List<ITorrentItemWrapper>? FilterDownloadsToChangeCategory(List<ITorrentItemWrapper>? downloads, UnlinkedConfig unlinkedConfig)
    {
        return downloads
            ?.Where(x => !string.IsNullOrEmpty(x.DownloadId))
            .Where(x => unlinkedConfig.Categories.Any(cat => cat.Equals(x.Category, StringComparison.InvariantCultureIgnoreCase)))
            .Where(x =>
            {
                if (unlinkedConfig.UseTag && x is QBitItemWrapper qBitItemWrapper)
                {
                    return !qBitItemWrapper.Tags.Any(tag =>
                        tag.Equals(unlinkedConfig.TargetCategory, StringComparison.InvariantCultureIgnoreCase));
                }

                return true;
            })
            .ToList();
    }

    /// <inheritdoc/>
    public override async Task DeleteDownload(IDownloadItem item, bool deleteSourceFiles)
    {
        await EnsureTorrentExistsAsync(item.DownloadId);
        await RunTorrentWriteAsync(item.DownloadId, () => _client.DeleteAsync([item.DownloadId], deleteSourceFiles));
    }

    /// <inheritdoc/>
    public async Task StopDownload(IDownloadItem item)
    {
        await EnsureTorrentExistsAsync(item.DownloadId);
        await RunTorrentWriteAsync(item.DownloadId, () => _client.PauseAsync([item.DownloadId]));
    }

    /// <inheritdoc cref="IErrorRecoveryCapable.ResumeDownload"/>
    public async Task ResumeDownload(IDownloadItem item)
    {
        await _client.ResumeAsync([item.DownloadId]);
    }

    /// <inheritdoc/>
    public async Task CreateCategoryAsync(string name)
    {
        IReadOnlyDictionary<string, Category>? existingCategories = await _client.GetCategoriesAsync();

        if (existingCategories.Any(x => x.Value.Name.Equals(name, StringComparison.InvariantCultureIgnoreCase)))
        {
            return;
        }

        _logger.LogDebug("Creating category {Name}", name);

        await _dryRunInterceptor.InterceptAsync(() => CreateCategory(name));
    }

    /// <inheritdoc/>
    public async Task<IEnumerable<(string FilePath, HardLinkScanAction Action)>?> GetHardLinkScanItemsAsync(ITorrentItemWrapper torrent)
    {
        QBitItemWrapper qBitTorrent = (QBitItemWrapper)torrent;
        IReadOnlyList<TorrentContent>? files = await _client.GetTorrentContentsAsync(qBitTorrent.DownloadId);

        if (files is null)
        {
            _logger.LogDebug("failed to find files for {Name}", qBitTorrent.Name);
            return null;
        }

        IEnumerable<(string FilePath, HardLinkScanAction Action)> BuildScanItems()
        {
            foreach (TorrentContent file in files)
            {
                if (!file.Index.HasValue)
                {
                    _logger.LogDebug("skip | file index is null for {Name}", qBitTorrent.Name);
                    yield return (string.Empty, HardLinkScanAction.TreatAsLinked);
                    yield break;
                }

                string filePath = PathHelper.NormalizeAndRemap(
                    Path.Combine(qBitTorrent.Info.SavePath, file.Name),
                    _downloadClientConfig.DownloadDirectorySource,
                    _downloadClientConfig.DownloadDirectoryTarget);

                yield return (filePath, file.Priority is TorrentContentPriority.Skip
                    ? HardLinkScanAction.SkipUnwanted
                    : HardLinkScanAction.CheckHardLinks);
            }
        }

        return BuildScanItems();
    }

    /// <inheritdoc/>
    public async Task ChangeCategoryInClientAsync(ITorrentItemWrapper torrent, string targetCategory, bool useTag)
    {
        await EnsureTorrentExistsAsync(torrent.DownloadId);
        await RunTorrentWriteAsync(torrent.DownloadId, () => ChangeCategory(torrent.DownloadId, targetCategory, useTag));

        // Later cleanup steps in this run reuse the wrapper, so it must hold the tag now in the client.
        if (useTag && torrent is QBitItemWrapper qBitTorrent)
        {
            qBitTorrent.Info.Tags = qBitTorrent.Tags
                .Append(targetCategory)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    private async Task EnsureTorrentExistsAsync(string hash)
    {
        if (!_confirmTorrentExistence)
        {
            return;
        }

        if (!await TorrentExistsAsync(hash))
        {
            throw new DownloadNotFoundException($"torrent no longer exists in the download client: {hash}");
        }
    }

    private async Task<bool> TorrentExistsAsync(string hash)
    {
        try
        {
            IReadOnlyList<TorrentContent>? files = await _client.GetTorrentContentsAsync(hash);
            return files is not null;
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    private static async Task RunTorrentWriteAsync(string hash, Func<Task> write)
    {
        try
        {
            await write();
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            throw new DownloadNotFoundException($"torrent no longer exists in the download client: {hash}");
        }
    }

    protected async Task CreateCategory(string name)
    {
        await _client.AddCategoryAsync(name);
    }

    protected virtual async Task ChangeCategory(string hash, string newCategory, bool useTag)
    {
        if (useTag)
        {
            await _client.AddTorrentTagAsync([hash], newCategory);
            return;
        }

        await _client.SetTorrentCategoryAsync([hash], newCategory);
    }
}
