using Cleanuparr.Domain.Entities;
using Cleanuparr.Infrastructure.Events.Interfaces;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Interceptors;

namespace Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;

/// <inheritdoc cref="ICategoryChangeService" />
public sealed class CategoryChangeService : ICategoryChangeService
{
    private readonly IDryRunInterceptor _dryRunInterceptor;
    private readonly IEventPublisher _eventPublisher;

    public CategoryChangeService(IDryRunInterceptor dryRunInterceptor, IEventPublisher eventPublisher)
    {
        _dryRunInterceptor = dryRunInterceptor;
        _eventPublisher = eventPublisher;
    }

    /// <inheritdoc/>
    public async Task<bool> ChangeCategoryAsync(
        ICategoryChangeCapable downloadService,
        ITorrentItemWrapper torrent,
        string targetCategory,
        bool useTag)
    {
        ContextProvider.Set(ContextProvider.Keys.ItemName, torrent.Name);
        ContextProvider.Set(ContextProvider.Keys.Hash, torrent.DownloadId);
        ContextProvider.SetDownloadClient(downloadService.ClientConfig);

        string currentCategory = torrent.Category ?? string.Empty;
        useTag = (downloadService is IFloodTagsCapable { UsesFloodTags: true }) || (useTag && downloadService is ITaggingCapable);

        await _dryRunInterceptor.InterceptAsync(() => downloadService.ChangeCategoryInClientAsync(torrent, targetCategory, useTag));

        await _eventPublisher.PublishCategoryChanged(currentCategory, targetCategory, useTag);

        if (!useTag)
        {
            torrent.Category = targetCategory;
        }

        return useTag;
    }
}
