using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Extensions;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.Files;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;

/// <inheritdoc cref="IUnlinkedDownloadsService" />
public sealed class UnlinkedDownloadsService : IUnlinkedDownloadsService
{
    private readonly ILogger<UnlinkedDownloadsService> _logger;
    private readonly DataContext _dataContext;
    private readonly IHardLinkFileService _hardLinkFileService;
    private readonly ICategoryChangeService _categoryChangeService;
    private readonly IHardLinkScanner _hardLinkScanner;

    public UnlinkedDownloadsService(
        ILogger<UnlinkedDownloadsService> logger,
        DataContext dataContext,
        IHardLinkFileService hardLinkFileService,
        ICategoryChangeService categoryChangeService,
        IHardLinkScanner hardLinkScanner)
    {
        _logger = logger;
        _dataContext = dataContext;
        _hardLinkFileService = hardLinkFileService;
        _categoryChangeService = categoryChangeService;
        _hardLinkScanner = hardLinkScanner;
    }

    public async Task ProcessAsync(IUnlinkedCapable downloadService, List<ITorrentItemWrapper> clientDownloads, CancellationToken cancellationToken = default)
    {
        UnlinkedConfig? unlinkedConfig = await DownloadCleanerClientSettings.GetEnabledUnlinkedConfigAsync(
            _dataContext, downloadService.ClientConfig.Id, cancellationToken);
        await ProcessAsync(downloadService, clientDownloads, unlinkedConfig, cancellationToken);
    }

    public async Task ProcessAsync(
        IUnlinkedCapable downloadService,
        List<ITorrentItemWrapper> clientDownloads,
        DownloadCleanerClientSettingsSnapshot settings,
        CancellationToken cancellationToken = default)
    {
        await ProcessAsync(downloadService, clientDownloads, settings.UnlinkedConfig, cancellationToken);
    }

    private async Task ProcessAsync(
        IUnlinkedCapable downloadService,
        List<ITorrentItemWrapper> clientDownloads,
        UnlinkedConfig? unlinkedConfig,
        CancellationToken cancellationToken)
    {
        if (unlinkedConfig is null)
        {
            return;
        }
        
        if (unlinkedConfig.Categories.Count is 0)
        {
            _logger.LogWarning("Unlinked config is enabled but no categories are configured for {name}", downloadService.ClientConfig.Name);
            return;
        }

        try
        {
            List<ITorrentItemWrapper>? downloadsToChangeCategory = downloadService is IUnlinkedFilterCapable filterCapable
                ? filterCapable.FilterDownloadsToChangeCategory(clientDownloads, unlinkedConfig)
                : FilterDownloadsToChangeCategory(clientDownloads, unlinkedConfig);

            if (downloadsToChangeCategory?.Count is null or 0)
            {
                return;
            }

            if (unlinkedConfig.IgnoredRootDirs.Count > 0)
            {
                _hardLinkFileService.PopulateFileCounts(unlinkedConfig.IgnoredRootDirs);
            }

            _logger.LogInformation("Evaluating {count} downloads for hardlinks", downloadsToChangeCategory.Count);

            try
            {
                await downloadService.CreateCategoryAsync(unlinkedConfig.TargetCategory);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create category {category}", unlinkedConfig.TargetCategory);
            }

            await ChangeCategoryForNoHardLinksAsync(downloadService, downloadsToChangeCategory, unlinkedConfig, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to process unlinked downloads for {clientName}", downloadService.ClientConfig.Name);
        }

        _logger.LogInformation("Finished hardlinks evaluation");
    }

    private static List<ITorrentItemWrapper> FilterDownloadsToChangeCategory(List<ITorrentItemWrapper> downloads, UnlinkedConfig unlinkedConfig) =>
        downloads
            .Where(x => !string.IsNullOrEmpty(x.DownloadId))
            .Where(x => unlinkedConfig.Categories.Any(cat => x.MatchesCategory(cat)))
            .Where(x => !x.MatchesCategory(unlinkedConfig.TargetCategory))
            .ToList();

    private async Task ChangeCategoryForNoHardLinksAsync(
        IUnlinkedCapable downloadService,
        List<ITorrentItemWrapper> downloads,
        UnlinkedConfig unlinkedConfig,
        CancellationToken cancellationToken)
    {
        foreach (ITorrentItemWrapper torrent in downloads)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrEmpty(torrent.DownloadId) || string.IsNullOrEmpty(torrent.Name) || string.IsNullOrEmpty(torrent.Category))
            {
                continue;
            }

            ContextProvider.Set(ContextProvider.Keys.ItemName, torrent.Name);
            ContextProvider.Set(ContextProvider.Keys.Hash, torrent.DownloadId);
            ContextProvider.SetDownloadClient(downloadService.ClientConfig);

            try
            {
                (bool hasHardlinks, bool hasErrors) = await _hardLinkScanner.ScanForHardLinksAsync(
                    downloadService,
                    torrent,
                    unlinkedConfig.IgnoredRootDirs.Count > 0,
                    cancellationToken);

                if (hasErrors)
                {
                    continue;
                }

                if (hasHardlinks)
                {
                    _logger.LogDebug("skip | download has hardlinks | {Name}", torrent.Name);
                    continue;
                }

                bool usedTag = await _categoryChangeService.ChangeCategoryAsync(downloadService, torrent, unlinkedConfig.TargetCategory, unlinkedConfig.UseTag);

                _logger.LogInformation(usedTag ? "tag added for {Name}" : "category changed for {Name}", torrent.Name);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (DownloadNotFoundException)
            {
                _logger.LogDebug("skip | torrent no longer exists in the download client | {Name}", torrent.Name);
            }
        }
    }
}
