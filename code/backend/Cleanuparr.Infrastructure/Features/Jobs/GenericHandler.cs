using Cleanuparr.Infrastructure.Helpers;
using Cleanuparr.Infrastructure.Features.LazyLibrarian;
using Cleanuparr.Infrastructure.Features.Seeker;
using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.Arr;
using Cleanuparr.Domain.Entities.Arr.Queue;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Events.Interfaces;
using Cleanuparr.Infrastructure.Features.Arr.ForceImport;
using Cleanuparr.Infrastructure.Features.Arr.Interfaces;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadRemover.Models;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Cleanuparr.Persistence.Models.Configuration.General;
using Cleanuparr.Persistence.Models.Configuration.MalwareBlocker;
using Cleanuparr.Persistence.Models.Configuration.QueueCleaner;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.Jobs;

public abstract class GenericHandler : IHandler
{
    protected readonly ILogger<GenericHandler> _logger;
    protected readonly DataContext _dataContext;
    protected readonly IMemoryCache _cache;
    protected readonly ChannelWriter<QueueItemRemoveRequest> _removalQueue;
    protected readonly IArrClientFactory _arrClientFactory;
    protected readonly IArrQueueReader _arrQueueReader;
    protected readonly IDownloadServiceFactory _downloadServiceFactory;
    protected readonly IDryRunInterceptor _dryRunInterceptor;
    private readonly IEventPublisher _eventPublisher;
    protected readonly IForceImportService _forceImportService;
    private IReadOnlyList<IDownloadService>? _downloadServices;

    protected GenericHandler(
        ILogger<GenericHandler> logger,
        DataContext dataContext,
        IMemoryCache cache,
        ChannelWriter<QueueItemRemoveRequest> removalQueue,
        IArrClientFactory arrClientFactory,
        IArrQueueReader arrQueueReader,
        IDownloadServiceFactory downloadServiceFactory,
        IEventPublisher eventPublisher,
        IDryRunInterceptor dryRunInterceptor,
        IForceImportService forceImportService
    )
    {
        _forceImportService = forceImportService;
        _logger = logger;
        _cache = cache;
        _removalQueue = removalQueue;
        _arrClientFactory = arrClientFactory;
        _arrQueueReader = arrQueueReader;
        _downloadServiceFactory = downloadServiceFactory;
        _eventPublisher = eventPublisher;
        _dataContext = dataContext;
        _dryRunInterceptor = dryRunInterceptor;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        await DataContext.Lock.WaitAsync(cancellationToken);

        try
        {
            ContextProvider.Set(nameof(GeneralConfig), await _dataContext.GeneralConfigs.AsNoTracking().FirstAsync(cancellationToken));
            ContextProvider.Set(nameof(InstanceType.Sonarr), await _dataContext.ArrConfigs.AsNoTracking()
                .Include(x => x.Instances)
                .FirstAsync(x => x.Type == InstanceType.Sonarr, cancellationToken));
            ContextProvider.Set(nameof(InstanceType.Radarr), await _dataContext.ArrConfigs.AsNoTracking()
                .Include(x => x.Instances)
                .FirstAsync(x => x.Type == InstanceType.Radarr, cancellationToken));
            ContextProvider.Set(nameof(InstanceType.Lidarr), await _dataContext.ArrConfigs.AsNoTracking()
                .Include(x => x.Instances)
                .FirstAsync(x => x.Type == InstanceType.Lidarr, cancellationToken));
            ContextProvider.Set(nameof(InstanceType.Readarr), await _dataContext.ArrConfigs.AsNoTracking()
                .Include(x => x.Instances)
                .FirstAsync(x => x.Type == InstanceType.Readarr, cancellationToken));
            ContextProvider.Set(nameof(InstanceType.Chaptarr), await _dataContext.ArrConfigs.AsNoTracking()
                .Include(x => x.Instances)
                .FirstAsync(x => x.Type == InstanceType.Chaptarr, cancellationToken));
            ContextProvider.Set(nameof(InstanceType.Whisparr), await _dataContext.ArrConfigs.AsNoTracking()
                .Include(x => x.Instances)
                .FirstAsync(x => x.Type == InstanceType.Whisparr, cancellationToken));
            ContextProvider.Set(nameof(InstanceType.Sportarr), await _dataContext.ArrConfigs.AsNoTracking()
                .Include(x => x.Instances)
                .FirstAsync(x => x.Type == InstanceType.Sportarr, cancellationToken));
            ContextProvider.Set(nameof(InstanceType.LazyLibrarian), await _dataContext.ArrConfigs.AsNoTracking()
                .Include(x => x.Instances)
                .FirstAsync(x => x.Type == InstanceType.LazyLibrarian, cancellationToken));
            ContextProvider.Set(nameof(QueueCleanerConfig), await _dataContext.QueueCleanerConfigs.AsNoTracking().FirstAsync(cancellationToken));
            ContextProvider.Set(nameof(ContentBlockerConfig), await _dataContext.ContentBlockerConfigs.AsNoTracking().FirstAsync(cancellationToken));
            ContextProvider.Set(nameof(DownloadCleanerConfig), await _dataContext.DownloadCleanerConfigs.AsNoTracking().FirstAsync(cancellationToken));
            // A kind this build does not know has no service to build.
            ContextProvider.Set(nameof(DownloadClientConfig), (await _dataContext.DownloadClients.AsNoTracking()
                    .Where(x => x.Enabled)
                    .ToListAsync(cancellationToken))
                .Where(x => !EnumSentinel.IsUnknown(x.TypeName) && !EnumSentinel.IsUnknown(x.Type))
                .ToList());
        }
        finally
        {
            DataContext.Lock.Release();
        }

        try
        {
            await ExecuteInternalAsync(cancellationToken);
        }
        finally
        {
            DisposeDownloadServices();
        }
    }

    protected abstract Task ExecuteInternalAsync(CancellationToken cancellationToken = default);
    
    protected abstract Task ProcessInstanceAsync(ArrInstance instance, CancellationToken cancellationToken);

    protected async Task ProcessArrConfigAsync(ArrConfig config, bool throwOnFailure = false, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var enabledInstances = config.Instances
            .Where(x => x.Enabled)
            .ToList();

        if (enabledInstances.Count is 0)
        {
            _logger.LogDebug($"Skip processing {config.Type}. No enabled instances found");
            return;
        }

        foreach (ArrInstance arrInstance in enabledInstances)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                await ProcessInstanceAsync(arrInstance, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "failed to process {Type} instance | {Url}", config.Type, arrInstance.Url);

                if (throwOnFailure)
                {
                    throw;
                }
            }
        }
    }

    protected async Task PublishQueueItemRemoveRequest(
        ArrInstance instance,
        IReadOnlyList<QueueRecord> records,
        bool removeFromClient,
        DeleteReason deleteReason,
        bool skipSearch = false,
        DownloadClientConfig? downloadClient = null,
        bool changeCategory = false
    )
    {
        QueueRecord record = records[0];
        bool isPack = records.Count > 1;

        if (_cache.TryGetValue(CacheKeys.DownloadMarkedForRemoval(record.DownloadId, instance.Url), out bool _))
        {
            _logger.LogDebug("skip removal request | already marked for removal | {Title}", record.Title);
            return;
        }

        InstanceType instanceType = instance.ArrConfig.Type;

        ArrRemovalTarget target = new()
        {
            Record = record,
            SearchItem = GetRecordSearchItem(instanceType, instance.Version, record, isPack),
            AdditionalSearchItems = SeekerApps.SearchesEventsOnly(instance) && isPack
                ? GetAdditionalEventSearchItems(instanceType, instance.Version, records)
                : [],
            RemoveFromClient = removeFromClient,
            ChangeCategory = changeCategory,
        };

        await PublishRemovalRequest(instance, target, deleteReason, skipSearch, downloadClient);
    }

    protected async Task PublishRemovalRequest(
        ArrInstance instance,
        RemovalTarget target,
        DeleteReason deleteReason,
        bool skipSearch = false,
        DownloadClientConfig? downloadClient = null
    )
    {
        bool isDryRun = await _dryRunInterceptor.IsDryRunEnabled();

        QueueItemRemoveRequest removeRequest = new()
        {
            Instance = instance,
            Target = target,
            DeleteReason = deleteReason,
            JobRunId = ContextProvider.GetJobRunId(),
            SkipSearch = skipSearch,
            DownloadClient = downloadClient,
            IsDryRun = isDryRun,
        };

        string downloadRemovalKey = CacheKeys.DownloadMarkedForRemoval(target.DownloadId, instance.Url);
        _cache.Set(downloadRemovalKey, true);

        await _removalQueue.WriteAsync(removeRequest);

        // The mark above lives only while the removal is in flight, and its absence must not read as an import.
        if (!isDryRun)
        {
            _forceImportService.Forget(instance, target.DownloadId);
        }

        // Set context for event
        if (downloadClient is not null)
        {
            ContextProvider.SetDownloadClient(downloadClient);
        }

        _logger.LogInformation("item marked for removal | {Title} | {Url}", target.Title, instance.Url);
        await _eventPublisher.PublishAsync(EventType.DownloadMarkedForDeletion, "Download marked for deletion", EventSeverity.Important,
            configure: e =>
            {
                e.ItemTitle = target.Title;
                e.ItemHash = target.DownloadId;
            });
    }
    
    private IReadOnlyList<SearchItem> GetAdditionalEventSearchItems(InstanceType type, float version, IReadOnlyList<QueueRecord> records)
    {
        return records
            .Skip(1)
            .Where(record => record.EpisodeId > 0 && record.EpisodeId != records[0].EpisodeId)
            .DistinctBy(record => record.EpisodeId)
            .Select(record => GetRecordSearchItem(type, version, record))
            .ToList();
    }

    protected SearchItem GetRecordSearchItem(InstanceType type, float version, QueueRecord record, bool isPack = false)
    {
        return type switch
        {
            InstanceType.Sonarr when !isPack => new SeriesSearchItem
            {
                Id = record.EpisodeId,
                SeriesId = record.SeriesId,
                SearchType = SeriesSearchType.Episode
            },
            InstanceType.Sonarr when isPack => new SeriesSearchItem
            {
                Id = record.SeasonNumber,
                SeriesId = record.SeriesId,
                SearchType = SeriesSearchType.Season
            },
            InstanceType.Sportarr => new SeriesSearchItem
            {
                Id = record.EpisodeId,
                SeriesId = record.SeriesId,
                SearchType = SeriesSearchType.Episode
            },
            InstanceType.Radarr => new SearchItem
            {
                Id = record.MovieId
            },
            InstanceType.Lidarr => new SearchItem
            {
                Id = record.AlbumId
            },
            InstanceType.Readarr or InstanceType.Chaptarr => new SearchItem
            {
                Id = record.BookId
            },
            InstanceType.Whisparr when version is 2 && !isPack => new SeriesSearchItem
            {
                Id = record.EpisodeId,
                SeriesId = record.SeriesId,
                SearchType = SeriesSearchType.Episode
            },
            InstanceType.Whisparr when version is 2 && isPack => new SeriesSearchItem
            {
                Id = record.SeasonNumber,
                SeriesId = record.SeriesId,
                SearchType = SeriesSearchType.Season
            },
            InstanceType.Whisparr when version is 3 => new SearchItem
            {
                Id = record.MovieId
            },
            _ => throw new NotImplementedException($"instance type {type} is not yet supported")
        };
    }

    /// <summary>
    /// The client delete comes first.
    /// LazyLibrarian clears a snatch only once the client no longer holds the download.
    /// </summary>
    protected async Task ProcessLazyLibrarianDecisionsAsync(
        ArrInstance instance,
        IReadOnlyList<LazyLibrarianRemovalDecision> decisions,
        CancellationToken cancellationToken = default
    )
    {
        foreach (LazyLibrarianRemovalDecision decision in decisions)
        {
            string downloadRemovalKey = CacheKeys.DownloadMarkedForRemoval(decision.Item.DownloadId, instance.Url);

            if (_cache.TryGetValue(downloadRemovalKey, out bool _))
            {
                _logger.LogDebug("skip | already marked for removal | {Title}", decision.Item.Title);
                continue;
            }

            bool wanted = decision.RemoveFromClient && !decision.Item.WasAdoptedByLazyLibrarian;
            bool removedFromClient = await TryRemoveFromClientAsync(decision);

            if (wanted && !removedFromClient)
            {
                continue;
            }

            LazyLibrarianRemovalTarget target = new()
            {
                Item = decision.Item,
                RemovedFromClient = removedFromClient,
            };

            try
            {
                await PublishRemovalRequest(instance, target, decision.DeleteReason, downloadClient: decision.DownloadClient);
            }
            catch (Exception exception)
            {
                // A failed publish must not skip the next decision.
                _logger.LogError(
                    exception,
                    "failed to mark item for removal | removed from client: {Removed} | {Hash} | {Title}",
                    removedFromClient, decision.Item.DownloadId, decision.Item.Title
                );
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private async Task<bool> TryRemoveFromClientAsync(LazyLibrarianRemovalDecision decision)
    {
        if (!decision.RemoveFromClient)
        {
            return false;
        }

        // LazyLibrarian refuses to remove a task it adopted.
        if (decision.Item.WasAdoptedByLazyLibrarian)
        {
            _logger.LogInformation(
                "keeping download | LazyLibrarian adopted it | {Title} | {Hash}",
                decision.Item.Title, decision.Item.DownloadId
            );

            return false;
        }

        if (decision.DownloadService is null || decision.Download is null)
        {
            _logger.LogWarning(
                "skip lazylibrarian delete | download reference unavailable | {Title} | {Hash}",
                decision.Item.Title, decision.Item.DownloadId
            );

            return false;
        }

        try
        {
            await _dryRunInterceptor.InterceptAsync(() => decision.DownloadService.DeleteDownload(decision.Download, true));
            _logger.LogInformation(
                "download removed from download client {Client} | {Title}",
                decision.DownloadService.ClientConfig.Name, decision.Item.Title
            );

            return true;
        }
        catch (DownloadNotFoundException)
        {
            _logger.LogInformation(
                "download already absent from download client {Client} | {Title}",
                decision.DownloadService.ClientConfig.Name, decision.Item.Title
            );

            return true;
        }
        catch (Exception exception)
        {
            _logger.LogError(
                exception,
                "failed to remove download from download client {Client} | {Hash} | {Title}",
                decision.DownloadService.ClientConfig.Name, decision.Item.DownloadId, decision.Item.Title
            );

            return false;
        }
    }


    protected async Task<IReadOnlyList<IDownloadService>> GetInitializedDownloadServicesAsync(CancellationToken cancellationToken = default)
    {
        if (_downloadServices is not null)
        {
            return _downloadServices;
        }

        List<DownloadClientConfig> downloadClientConfigs = ContextProvider.Get<List<DownloadClientConfig>>(nameof(DownloadClientConfig));
        List<IDownloadService> downloadServices = [];

        try
        {
            foreach (DownloadClientConfig config in downloadClientConfigs)
            {
                cancellationToken.ThrowIfCancellationRequested();

                IDownloadService? downloadService = null;

                try
                {
                    downloadService = _downloadServiceFactory.GetDownloadService(config);
                    await downloadService.LoginAsync().WaitAsync(cancellationToken);
                    downloadServices.Add(downloadService);
                    _logger.LogDebug("Created download service for {Name}", config.Name);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    if (downloadService is not null)
                    {
                        DisposeDownloadService(downloadService);
                    }

                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error creating download service for {Name}", config.Name);

                    if (downloadService is not null)
                    {
                        DisposeDownloadService(downloadService);
                    }
                }
            }
        }
        catch
        {
            DisposeDownloadServices(downloadServices);
            throw;
        }

        if (downloadServices.Count is 0)
        {
            _logger.LogDebug("No valid download clients found");
        }
        else
        {
            _logger.LogDebug("Initialized {Count} download clients", downloadServices.Count);
        }

        _downloadServices = downloadServices;
        return _downloadServices;
    }

    private void DisposeDownloadServices()
    {
        if (_downloadServices is null)
        {
            return;
        }

        IReadOnlyList<IDownloadService> downloadServices = _downloadServices;
        _downloadServices = null;
        DisposeDownloadServices(downloadServices);
    }

    private void DisposeDownloadServices(IEnumerable<IDownloadService> downloadServices)
    {
        foreach (IDownloadService downloadService in downloadServices)
        {
            DisposeDownloadService(downloadService);
        }
    }

    private void DisposeDownloadService(IDownloadService downloadService)
    {
        try
        {
            downloadService.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to dispose download service {Name}", downloadService.ClientConfig.Name);
        }
    }

    /// <summary>
    /// Maps a queue record's protocol to the download client type that serves it, or null for an unknown protocol.
    /// </summary>
    protected static DownloadClientType? GetClientType(QueueRecord record)
    {
        if (record.Protocol.Contains("torrent", StringComparison.InvariantCultureIgnoreCase))
        {
            return DownloadClientType.Torrent;
        }

        if (record.Protocol.Contains("usenet", StringComparison.InvariantCultureIgnoreCase))
        {
            return DownloadClientType.Usenet;
        }

        return null;
    }

    /// <summary>
    /// Runs <paramref name="check"/> against each <typeparamref name="TCapable"/> client of the record's protocol until one finds the download.
    /// </summary>
    /// <returns>The finding client's result and config, or a default result and null when no client found it.</returns>
    protected async Task<(TResult Result, DownloadClientConfig? FoundIn)> FindInClientsAsync<TCapable, TResult>(
        QueueRecord record,
        IReadOnlyList<IDownloadService> downloadServices,
        Func<TCapable, Task<TResult>> check,
        Func<TResult, bool> isFound,
        CancellationToken cancellationToken = default
    )
        where TCapable : IDownloadService
        where TResult : new()
    {
        DownloadClientType? clientType = GetClientType(record);

        if (clientType is null)
        {
            return (new TResult(), null);
        }

        string clientTypeName = clientType.Value.ToString().ToLowerInvariant();
        List<TCapable> matchingClients = downloadServices
            .OfType<TCapable>()
            .Where(x => x.ClientConfig.Type == clientType)
            .ToList();

        if (matchingClients.Count is 0)
        {
            _logger.LogDebug("No {ClientType} clients enabled", clientTypeName);
            return (new TResult(), null);
        }

        foreach (TCapable downloadService in matchingClients)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                TResult result = await check(downloadService);

                if (isFound(result))
                {
                    return (result, downloadService.ClientConfig);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error checking download {DName} with download client {CName}",
                    record.Title, downloadService.ClientConfig.Name);
            }
        }

        _logger.LogWarning("Download not found in any {ClientType} client | {Title}", clientTypeName, record.Title);
        return (new TResult(), null);
    }
}