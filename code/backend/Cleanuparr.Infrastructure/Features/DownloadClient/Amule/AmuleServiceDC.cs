using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.Amule.Request;
using Cleanuparr.Domain.Entities.Amule.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Shared.Helpers;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.Amule;

public partial class AmuleService
{
    /// <summary>
    /// A finished download leaves amuled's queue, so the seeding files come from the shared list.
    /// </summary>
    public override async Task<List<ITorrentItemWrapper>> GetSeedingDownloads()
    {
        List<AmuleSharedFile>? shared = await _client.GetSharedAsync();
        if (shared is null)
        {
            return [];
        }

        List<AmuleCategory> categories = await GetCategoriesAsync();
        List<ITorrentItemWrapper> seeding = [];

        foreach (AmuleSharedFile file in shared.Where(x => !x.Incomplete && !string.IsNullOrEmpty(x.Hash)))
        {
            AmuleSharedFileDetail? detail = await _client.GetSharedFileAsync(file.Hash!);
            if (detail is null)
            {
                continue;
            }

            seeding.Add(new AmuleItemWrapper(detail, ResolveCategoryName(detail.Directory, categories), _timeProvider.GetUtcNow()));
        }

        return seeding;
    }

    /// <inheritdoc/>
    public override async Task<List<IDownloadItem>> GetAllDownloadsLite()
    {
        List<AmuleDownload> downloads = await GetDownloadListAsync();
        List<AmuleSharedFile> shared = await _client.GetSharedAsync() ?? throw new AmuleClientException("aMule returned no shared file list");
        List<AmuleCategory> categories = await GetCategoriesAsync();

        List<AmuleSharedFile> finished = shared.Where(x => !x.Incomplete).ToList();
        HashSet<string> finishedHashes = finished
            .Select(x => x.Hash ?? string.Empty)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // A finished file can still sit in the queue until aMule clears it. The shared row is the lasting one.
        List<AmuleDownload> active = downloads.Where(x => !finishedHashes.Contains(x.Hash ?? string.Empty)).ToList();

        List<IDownloadItem> items = [];

        foreach (AmuleDownload download in active.Where(x => !string.IsNullOrEmpty(x.Hash)))
        {
            AmuleCategory? category = categories.FirstOrDefault(x => x.Index == download.CategoryIndex);
            items.Add(new AmuleItemWrapper(download, category?.Name ?? string.Empty, category?.SavePath ?? string.Empty));
        }

        foreach (AmuleSharedFile file in finished.Where(x => !string.IsNullOrEmpty(x.Hash)))
        {
            AmuleSharedFileDetail? detail = await _client.GetSharedFileAsync(file.Hash!);
            if (detail is not null)
            {
                items.Add(new AmuleItemWrapper(detail, ResolveCategoryName(detail.Directory, categories), _timeProvider.GetUtcNow()));
            }
        }

        ThrowIfTorrentListCollapsed(active.Count + finished.Count, items.Count);

        return items;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// An aMule download is one file named after the download, so the name stands in for a file list.
    /// aMule keeps partial files in its temp directory, which no download item points at, so that directory is claimed too.
    /// </remarks>
    public override async Task<IReadOnlyList<string>> GetClaimedPathsAsync(IReadOnlyList<IDownloadItem> downloads)
    {
        AmuleDirectoriesPreferences? directories = (await _client.GetPreferencesAsync())?.Directories;

        if (string.IsNullOrWhiteSpace(directories?.TempPath))
        {
            throw new AmuleClientException("aMule reported no temp directory, so its partial files cannot be claimed");
        }

        List<string> claimed = (await BuildClaimedPathsAsync(downloads, _ => Task.FromResult<IReadOnlyCollection<string>>([]))).ToList();
        claimed.Add(RemapAndTrim(directories.TempPath));

        if (!string.IsNullOrWhiteSpace(directories.IncomingPath))
        {
            claimed.Add(RemapAndTrim(directories.IncomingPath));
        }

        return claimed;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// An active download is cancelled with its partial files.
    /// A finished file is deleted from disk, which is the only way it leaves aMule, so <paramref name="deleteSourceFiles"/> has no effect on it.
    /// </remarks>
    public override async Task DeleteDownload(IDownloadItem item, bool deleteSourceFiles)
    {
        string hash = GetHash(item);
        AmuleItemWrapper? wrapper = item as AmuleItemWrapper;
        AmuleSharedFileDetail? finished = wrapper?.SharedFile;

        // A finished download can linger in the queue, and the queue delete refuses it.
        if (finished is null && wrapper?.Download is { } queued
            && AmuleDownloadStatusExtensions.Parse(queued.Status) is AmuleDownloadStatus.Completed)
        {
            finished = await _client.GetSharedFileAsync(hash);

            if (finished is null)
            {
                _logger.LogDebug("skip delete | finished file is no longer shared | {Name}", item.Name);
                return;
            }
        }

        if (finished is null)
        {
            await _client.DeleteDownloadAsync(hash);
            return;
        }

        await _client.DeleteSharedFileAsync(hash, new AmuleSharedConfirmedTarget
        {
            Ecid = finished.Ecid,
            Name = finished.Name ?? string.Empty,
            Directory = finished.Directory ?? string.Empty,
            Incomplete = false,
        });
    }

    /// <summary>
    /// aMule cannot stop sharing a finished file, so seeding rules never stop one.
    /// This only serves an active download.
    /// </summary>
    public override async Task StopDownload(IDownloadItem item)
    {
        await _client.SetActionAsync(GetHash(item), "stop");
    }

    /// <inheritdoc cref="IErrorRecoveryCapable.ResumeDownload"/>
    public async Task ResumeDownload(IDownloadItem item)
    {
        await _client.SetActionAsync(GetHash(item), "resume");
    }

    public override async Task CreateCategoryAsync(string name)
    {
        List<AmuleCategory> existingCategories = await GetCategoriesAsync();

        if (existingCategories.Any(x => string.Equals(x.Name, name, StringComparison.InvariantCultureIgnoreCase)))
        {
            return;
        }

        _logger.LogDebug("Creating category {Name}", name);

        await _dryRunInterceptor.InterceptAsync(() => _client.CreateCategoryAsync(name));
    }

    /// <inheritdoc/>
    /// <remarks>A finished file is one path. An active download has no files on disk to link.</remarks>
    protected override Task<IEnumerable<(string FilePath, HardLinkScanAction Action)>?> GetHardLinkScanItemsAsync(ITorrentItemWrapper torrent)
    {
        if (torrent is not AmuleItemWrapper { SharedFile: not null } wrapper)
        {
            return Task.FromResult<IEnumerable<(string FilePath, HardLinkScanAction Action)>?>(null);
        }

        string filePath = PathHelper.NormalizeAndRemap(
            Path.Combine(wrapper.SavePath, wrapper.Name),
            _downloadClientConfig.DownloadDirectorySource,
            _downloadClientConfig.DownloadDirectoryTarget);

        IEnumerable<(string FilePath, HardLinkScanAction Action)> scanItems = [(filePath, HardLinkScanAction.CheckHardLinks)];

        return Task.FromResult<IEnumerable<(string FilePath, HardLinkScanAction Action)>?>(scanItems);
    }

    /// <inheritdoc/>
    protected override async Task ChangeCategoryInClientAsync(ITorrentItemWrapper torrent, string targetCategory, bool useTag)
    {
        List<AmuleCategory> categories = await GetCategoriesAsync();
        AmuleCategory? category = categories.FirstOrDefault(x => string.Equals(x.Name, targetCategory, StringComparison.InvariantCultureIgnoreCase));

        if (category is null)
        {
            throw new AmuleClientException($"aMule has no category named '{targetCategory}'");
        }

        await _client.SetCategoryAsync(GetHash(torrent), category.Index);
    }

    private static string GetHash(IDownloadItem item) =>
        item is AmuleItemWrapper wrapper ? wrapper.Hash : item.DownloadId.ToLowerInvariant();
}
