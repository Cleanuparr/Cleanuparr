using System.Threading.Channels;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Events.Interfaces;
using Cleanuparr.Infrastructure.Features.Arr.Interfaces;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadRemover.Models;
using Cleanuparr.Infrastructure.Features.Files;
using Cleanuparr.Infrastructure.Features.Jobs;
using Cleanuparr.Infrastructure.Features.LazyLibrarian;
using Cleanuparr.Infrastructure.Features.MalwareBlocker;
using Cleanuparr.Infrastructure.Features.ItemStriker;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Infrastructure.Services;
using Cleanuparr.Infrastructure.Services.Interfaces;
using Cleanuparr.Persistence;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using NSubstitute;
using Cleanuparr.Infrastructure.Features.Arr.ForceImport;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;

/// <summary>
/// Base fixture for job handler tests providing common mock dependencies
/// </summary>
public class JobHandlerFixture : IDisposable
{
    public DataContext DataContext { get; private set; }
    public EventsContext EventsContext { get; private set; }
    public MemoryCache Cache { get; private set; }
    public Channel<QueueItemRemoveRequest> RemovalQueue { get; private set; }
    public IArrClientFactory ArrClientFactory { get; private set; }
    public IArrQueueReader ArrQueueReader { get; private set; }
    public IDownloadServiceFactory DownloadServiceFactory { get; private set; }
    public IEventPublisher EventPublisher { get; private set; }
    public IBlocklistProvider BlocklistProvider { get; private set; }
    public IHardLinkFileService HardLinkFileService { get; private set; }
    public IDryRunInterceptor DryRunInterceptor { get; private set; }
    public ILazyLibrarianService LazyLibrarianService { get; private set; }
    public IForceImportService ForceImportService { get; private set; }

    public IQueueCheckService QueueCheckService { get; private set; }
    public IFileBlockingService FileBlockingService { get; private set; }
    public ILazyLibrarianEvaluator LazyLibrarianServiceQC { get; private set; }
    public ILazyLibrarianEvaluator LazyLibrarianServiceCB { get; private set; }
    public FakeTimeProvider TimeProvider { get; private set; }
    public ISeedingRulesCleanupService SeedingRulesService { get; private set; }
    public IUnlinkedDownloadsService UnlinkedService { get; private set; }
    public IDeadTorrentService DeadTorrentService { get; private set; }
    public IOrphanedFilesCleanupService OrphanedFilesService { get; private set; }
    public ISeedingRuleEvaluator SeedingRuleEvaluator { get; private set; }
    public ILogger<SeedingRulesCleanupService> SeedingRulesLogger { get; private set; }
    public ILogger<UnlinkedDownloadsService> UnlinkedLogger { get; private set; }
    public ILogger<OrphanedFilesCleanupService> OrphanedFilesLogger { get; private set; }

    public JobHandlerFixture()
    {
        SubstituteHelper.ClearPendingArgSpecs();
        DataContext = TestDataContextFactory.Create();
        EventsContext = TestDataContextFactory.CreateEvents();
        Cache = new MemoryCache(new MemoryCacheOptions());
        RemovalQueue = Channel.CreateUnbounded<QueueItemRemoveRequest>();
        ArrClientFactory = Substitute.For<IArrClientFactory>();
        ArrQueueReader = Substitute.For<IArrQueueReader>();
        DownloadServiceFactory = Substitute.For<IDownloadServiceFactory>();
        EventPublisher = Substitute.For<IEventPublisher>();
        BlocklistProvider = Substitute.For<IBlocklistProvider>();
        HardLinkFileService = Substitute.For<IHardLinkFileService>();
        DryRunInterceptor = Substitute.For<IDryRunInterceptor>();
        LazyLibrarianService = Substitute.For<ILazyLibrarianService>();
        ForceImportService = Substitute.For<IForceImportService>();
        QueueCheckService = new QueueCheckService(
            Substitute.For<ILogger<QueueCheckService>>(),
            Substitute.For<IStriker>(),
            Substitute.For<IQueueRuleEvaluator>(),
            Substitute.For<IDryRunInterceptor>());
        FileBlockingService = new FileBlockingService(
            Substitute.For<ILogger<FileBlockingService>>(),
            Substitute.For<IFilenameEvaluator>(),
            Substitute.For<IBlocklistProvider>(),
            Substitute.For<IDryRunInterceptor>());
        LazyLibrarianServiceQC = Substitute.For<ILazyLibrarianEvaluator>();
        LazyLibrarianServiceCB = Substitute.For<ILazyLibrarianEvaluator>();
        TimeProvider = new FakeTimeProvider();
        RecreateCleanupServices();

        // Setup default behaviors
        SetupDefaultBehaviors();

        // Setup JobRunId in context for tests
        ContextProvider.SetJobRunId(Guid.NewGuid());
    }

    /// <summary>
    /// Builds real cleanup services bound to the current DataContext/mocks.
    /// Tests can replace any of them with substitutes before constructing
    /// the SUT.
    /// </summary>
    private void RecreateCleanupServices()
    {
        SeedingRulesLogger = Substitute.For<ILogger<SeedingRulesCleanupService>>();
        UnlinkedLogger = Substitute.For<ILogger<UnlinkedDownloadsService>>();
        OrphanedFilesLogger = Substitute.For<ILogger<OrphanedFilesCleanupService>>();
        SeedingRuleEvaluator = Substitute.For<ISeedingRuleEvaluator>();
        SeedingRulesService = new SeedingRulesCleanupService(
            SeedingRulesLogger,
            DataContext,
            SeedingRuleEvaluator,
            DryRunInterceptor,
            EventPublisher,
            TimeProvider,
            new HardLinkScanner(Substitute.For<ILogger<HardLinkScanner>>(), HardLinkFileService),
            HardLinkFileService);
        UnlinkedService = new UnlinkedDownloadsService(
            UnlinkedLogger,
            DataContext,
            HardLinkFileService,
            new CategoryChangeService(DryRunInterceptor, EventPublisher),
            new HardLinkScanner(Substitute.For<ILogger<HardLinkScanner>>(), HardLinkFileService));
        DeadTorrentService = Substitute.For<IDeadTorrentService>();
        OrphanedFilesService = new OrphanedFilesCleanupService(
            OrphanedFilesLogger,
            DataContext,
            TimeProvider,
            DryRunInterceptor,
            EventPublisher);
    }

    private void SetupDefaultBehaviors()
    {
        // EventPublisher methods return completed task by default
        EventPublisher.PublishAsync(
                default, default!, default, default, default, default)
            .ReturnsForAnyArgs(Task.CompletedTask);
    }

    /// <summary>
    /// Creates a mock logger for a specific handler type
    /// </summary>
    public ILogger<T> CreateLogger<T>() where T : GenericHandler
    {
        return Substitute.For<ILogger<T>>();
    }

    /// <summary>
    /// Creates a mock download service
    /// </summary>
    public IMockDownloadService CreateMockDownloadService(
        string clientName = "Test Client",
        Domain.Enums.DownloadClientTypeName typeName = Domain.Enums.DownloadClientTypeName.qBittorrent)
    {
        var mock = Substitute.For<IMockDownloadService>();
        mock.ClientConfig.Returns(new Cleanuparr.Persistence.Models.Configuration.DownloadClientConfig
        {
            Id = Guid.NewGuid(),
            Name = clientName,
            Type = typeName.ClientType(),
            TypeName = typeName,
            Enabled = true,
            Host = new Uri("http://localhost:8080")
        });
        mock.LoginAsync().Returns(Task.CompletedTask);
        return mock;
    }

    /// <summary>
    /// Sets up the DownloadServiceFactory to return the specified mock services
    /// </summary>
    public void SetupDownloadServices(params IDownloadService[] services)
    {
        foreach (var service in services)
        {
            DownloadServiceFactory.GetDownloadService(service.ClientConfig).Returns(service);
        }
    }

    /// <summary>
    /// Creates a fresh DataContext, disposing the old one
    /// </summary>
    public DataContext RecreateDataContext(bool seedData = true)
    {
        DataContext?.Dispose();
        DataContext = TestDataContextFactory.Create(seedData);
        EventsContext?.Dispose();
        EventsContext = TestDataContextFactory.CreateEvents();
        RecreateCleanupServices();
        return DataContext;
    }

    public void ResetMocks()
    {
        SubstituteHelper.ClearPendingArgSpecs();
        // Recreate all substitutes to clear received call state
        RemovalQueue = Channel.CreateUnbounded<QueueItemRemoveRequest>();
        ArrClientFactory = Substitute.For<IArrClientFactory>();
        ArrQueueReader = Substitute.For<IArrQueueReader>();
        DownloadServiceFactory = Substitute.For<IDownloadServiceFactory>();
        EventPublisher = Substitute.For<IEventPublisher>();
        BlocklistProvider = Substitute.For<IBlocklistProvider>();
        HardLinkFileService = Substitute.For<IHardLinkFileService>();
        DryRunInterceptor = Substitute.For<IDryRunInterceptor>();
        LazyLibrarianService = Substitute.For<ILazyLibrarianService>();
        LazyLibrarianServiceQC = Substitute.For<ILazyLibrarianEvaluator>();
        LazyLibrarianServiceCB = Substitute.For<ILazyLibrarianEvaluator>();
        ForceImportService = Substitute.For<IForceImportService>();
        Cache.Clear();
        TimeProvider = new FakeTimeProvider();
        RecreateCleanupServices();

        SetupDefaultBehaviors();

        // Setup fresh JobRunId for each test
        ContextProvider.SetJobRunId(Guid.NewGuid());
    }

    public void Dispose()
    {
        DataContext?.Dispose();
        EventsContext?.Dispose();
        Cache?.Dispose();
        GC.SuppressFinalize(this);
    }
}
