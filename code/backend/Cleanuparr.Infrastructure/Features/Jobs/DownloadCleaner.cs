using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.Arr.Queue;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Events.Interfaces;
using Cleanuparr.Infrastructure.Features.Arr.ForceImport;
using Cleanuparr.Infrastructure.Features.Arr.Interfaces;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadRemover.Models;
using Cleanuparr.Infrastructure.Features.LazyLibrarian;
using Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;
using Cleanuparr.Infrastructure.Helpers;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Cleanuparr.Persistence.Models.Configuration.General;
using System.Threading.Channels;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using LogContext = Serilog.Context.LogContext;

namespace Cleanuparr.Infrastructure.Features.Jobs;

public sealed class DownloadCleaner : GenericHandler
{
    private readonly HashSet<string> _downloadsProcessedByArrs = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeProvider _timeProvider;
    private readonly ISeedingRulesCleanupService _seedingRulesService;
    private readonly IUnlinkedDownloadsService _unlinkedService;
    private readonly IDeadTorrentService _deadTorrentService;
    private readonly IOrphanedFilesCleanupService _orphanedFilesService;
    private readonly ILazyLibrarianService _lazyLibrarianService;

    public DownloadCleaner(
        ILogger<DownloadCleaner> logger,
        DataContext dataContext,
        IMemoryCache cache,
        ChannelWriter<QueueItemRemoveRequest> removalQueue,
        IArrClientFactory arrClientFactory,
        IArrQueueReader arrQueueReader,
        IDownloadServiceFactory downloadServiceFactory,
        IEventPublisher eventPublisher,
        TimeProvider timeProvider,
        ISeedingRulesCleanupService seedingRulesService,
        IUnlinkedDownloadsService unlinkedService,
        IDeadTorrentService deadTorrentService,
        IOrphanedFilesCleanupService orphanedFilesService,
        IDryRunInterceptor dryRunInterceptor,
        IForceImportService forceImportService,
        ILazyLibrarianService lazyLibrarianService
    ) : base(
        logger, dataContext, cache, removalQueue,
        arrClientFactory, arrQueueReader, downloadServiceFactory, eventPublisher, dryRunInterceptor,
        forceImportService
    )
    {
        _timeProvider = timeProvider;
        _seedingRulesService = seedingRulesService;
        _unlinkedService = unlinkedService;
        _deadTorrentService = deadTorrentService;
        _orphanedFilesService = orphanedFilesService;
        _lazyLibrarianService = lazyLibrarianService;
    }

    protected override async Task ExecuteInternalAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<IDownloadService> downloadServices = await GetInitializedDownloadServicesAsync(cancellationToken);

        if (downloadServices.Count is 0)
        {
            _logger.LogWarning("Processing skipped because no download clients are configured");
            return;
        }

        await RunCleanupAsync(downloadServices, cancellationToken);
    }

    private async Task RunCleanupAsync(IReadOnlyList<IDownloadService> downloadServices, CancellationToken cancellationToken)
    {
        DownloadCleanerConfig config = ContextProvider.Get<DownloadCleanerConfig>();

        List<string> ignoredDownloads = [.. ContextProvider.Get<GeneralConfig>(nameof(GeneralConfig)).IgnoredDownloads, .. config.IgnoredDownloads];
        bool hasIgnoredDownloads = ignoredDownloads.Count > 0;

        Dictionary<ISeedingCleanupCapable, DownloadCleanerClientSettingsSnapshot> clientSettingsMap = new();
        Dictionary<ISeedingCleanupCapable, List<ITorrentItemWrapper>> downloadServiceToDownloadsMap = new();

        foreach (IDownloadService downloadService in downloadServices)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using IDisposable _ = LogContext.PushProperty(LogProperties.DownloadClientType, downloadService.ClientConfig.Type.ToString());
            using IDisposable _2 = LogContext.PushProperty(LogProperties.DownloadClientName, downloadService.ClientConfig.Name);

            try
            {
                // Usenet downloads do not seed - there is nothing for the seeding/unlinked/dead-torrent steps to evaluate.
                if (downloadService is not ISeedingCleanupCapable seedingCapableService)
                {
                    continue;
                }

                DownloadCleanerClientSettingsSnapshot settings = await DownloadCleanerClientSettings.LoadAsync(
                    _dataContext, seedingCapableService, cancellationToken);

                if (!settings.HasEnabledSettings)
                {
                    continue;
                }

                clientSettingsMap[seedingCapableService] = settings;
                bool includeTrackers = settings.NeedsTrackers(hasIgnoredDownloads);
                List<ITorrentItemWrapper> clientDownloads = await seedingCapableService.GetSeedingDownloads(includeTrackers).WaitAsync(cancellationToken);

                if (clientDownloads.Count > 0)
                {
                    downloadServiceToDownloadsMap[seedingCapableService] = clientDownloads;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to get seeding downloads from download client {clientName}", downloadService.ClientConfig.Name);
            }
        }

        int totalDownloads = downloadServiceToDownloadsMap.Values.Sum(x => x.Count);
        _logger.LogTrace("Found {count} seeding downloads across {clientCount} clients", totalDownloads, downloadServiceToDownloadsMap.Count);

        if (downloadServiceToDownloadsMap.Count > 0)
        {
            // wait for the downloads to appear in the arr queue
            await Task.Delay(TimeSpan.FromSeconds(10), _timeProvider, cancellationToken);

            await ProcessArrConfigAsync(ContextProvider.Get<ArrConfig>(nameof(InstanceType.Sonarr)), true, cancellationToken);
            await ProcessArrConfigAsync(ContextProvider.Get<ArrConfig>(nameof(InstanceType.Radarr)), true, cancellationToken);
            await ProcessArrConfigAsync(ContextProvider.Get<ArrConfig>(nameof(InstanceType.Lidarr)), true, cancellationToken);
            await ProcessArrConfigAsync(ContextProvider.Get<ArrConfig>(nameof(InstanceType.Readarr)), true, cancellationToken);
            await ProcessArrConfigAsync(ContextProvider.Get<ArrConfig>(nameof(InstanceType.Whisparr)), true, cancellationToken);
            await ProcessArrConfigAsync(ContextProvider.Get<ArrConfig>(nameof(InstanceType.Sportarr)), true, cancellationToken);
            await ProcessArrConfigAsync(ContextProvider.Get<ArrConfig>(nameof(InstanceType.LazyLibrarian)), true, cancellationToken);
            await ProcessArrConfigAsync(ContextProvider.Get<ArrConfig>(nameof(InstanceType.Chaptarr)), true, cancellationToken);

            foreach (KeyValuePair<ISeedingCleanupCapable, List<ITorrentItemWrapper>> pair in downloadServiceToDownloadsMap)
            {
                cancellationToken.ThrowIfCancellationRequested();

                List<ITorrentItemWrapper> filteredDownloads = [];

                foreach (ITorrentItemWrapper download in pair.Value)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (download.IsIgnored(ignoredDownloads))
                    {
                        _logger.LogDebug("skip | download is ignored | {name}", download.Name);
                        continue;
                    }

                    if (download.IsHeldBy(_downloadsProcessedByArrs))
                    {
                        _logger.LogDebug("skip | download is used by an arr | {name}", download.Name);
                        continue;
                    }

                    filteredDownloads.Add(download);
                }

                downloadServiceToDownloadsMap[pair.Key] = filteredDownloads;
            }

            foreach ((ISeedingCleanupCapable downloadService, List<ITorrentItemWrapper> clientDownloads) in downloadServiceToDownloadsMap)
            {
                cancellationToken.ThrowIfCancellationRequested();

                using IDisposable _ = LogContext.PushProperty(LogProperties.DownloadClientType, downloadService.ClientConfig.Type.ToString());
                using IDisposable _2 = LogContext.PushProperty(LogProperties.DownloadClientName, downloadService.ClientConfig.Name);

                DownloadCleanerClientSettingsSnapshot settings = clientSettingsMap[downloadService];

                // aMule cannot move a finished file between categories, so it is not IUnlinkedCapable.
                if (downloadService is IUnlinkedCapable unlinkedCapableService)
                {
                    await _unlinkedService.ProcessAsync(unlinkedCapableService, clientDownloads, settings, cancellationToken);
                }

                // rTorrent is IUnlinkedCapable but never reports a seeder count, so it is excluded here.
                if (downloadService is IDeadTorrentCapable deadTorrentCapable)
                {
                    try
                    {
                        await _deadTorrentService.ProcessAsync(deadTorrentCapable, clientDownloads, settings, cancellationToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to process dead torrents for download client {clientName}", downloadService.ClientConfig.Name);
                    }
                }

                await _seedingRulesService.CleanAsync(downloadService, clientDownloads, settings, cancellationToken);
            }
        }
        else
        {
            _logger.LogInformation("No seeding downloads found");
        }

        try
        {
            await _orphanedFilesService.ProcessAsync(downloadServices, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to process orphaned files");
        }
    }

    protected override async Task ProcessInstanceAsync(ArrInstance instance, CancellationToken cancellationToken)
    {
        using IDisposable _ = LogContext.PushProperty(LogProperties.Category, instance.ArrConfig.Type.ToString());
        using IDisposable _2 = LogContext.PushProperty(LogProperties.InstanceName, instance.Name);

        if (instance.ArrConfig.Type is InstanceType.LazyLibrarian)
        {
            // Magazines and comics are claimed here even though no job can act on them.
            IReadOnlyList<string> hashes = await _lazyLibrarianService.GetClaimedHashesAsync(instance, cancellationToken);

            foreach (string hash in hashes)
            {
                _downloadsProcessedByArrs.Add(hash);
            }

            return;
        }

        IArrClient arrClient = _arrClientFactory.GetClient(instance.ArrConfig.Type, instance.Version);

        List<QueueRecord> queueRecords = await _arrQueueReader.ReadAllAsync(arrClient, instance, cancellationToken);

        foreach (QueueRecord record in queueRecords.Where(x => !string.IsNullOrEmpty(x.DownloadId)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            _downloadsProcessedByArrs.Add(record.DownloadId);
        }
    }
}
