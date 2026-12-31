using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.Arr.Queue;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Arr;
using Cleanuparr.Infrastructure.Features.Arr.Interfaces;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.Jobs;
using Cleanuparr.Infrastructure.Features.LazyLibrarian;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Cleanuparr.Persistence.Models.Configuration.General;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs;

[Collection(JobHandlerCollection.Name)]
public class DownloadCleanerTests : IDisposable
{
    private readonly JobHandlerFixture _fixture;
    private readonly ILogger<DownloadCleaner> _logger;

    public DownloadCleanerTests(JobHandlerFixture fixture)
    {
        _fixture = fixture;
        _fixture.RecreateDataContext();
        _fixture.ResetMocks();
        _logger = _fixture.CreateLogger<DownloadCleaner>();
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }

    private DownloadCleaner CreateSut(IArrQueueReader? arrQueueReader = null, ILazyLibrarianService? lazyLibrarianService = null)
    {
        return new DownloadCleaner(
            _logger,
            _fixture.DataContext,
            _fixture.Cache,
            _fixture.RemovalQueue.Writer,
            _fixture.ArrClientFactory,
            arrQueueReader ?? _fixture.ArrQueueReader,
            _fixture.DownloadServiceFactory,
            _fixture.EventPublisher,
            _fixture.TimeProvider,
            _fixture.SeedingRulesService,
            _fixture.UnlinkedService,
            _fixture.DeadTorrentService,
            _fixture.OrphanedFilesService,
            _fixture.DryRunInterceptor,
            _fixture.ForceImportService,
            lazyLibrarianService ?? _fixture.LazyLibrarianService
        );
    }

    /// <summary>
    /// Executes the handler and advances time past the 10-second delay
    /// </summary>
    private Task ExecuteWithTimeAdvance(DownloadCleaner sut) =>
        _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

    #region ExecuteAsync Tests (inherited from GenericHandler)

    [Fact]
    public async Task ExecuteAsync_LoadsAllConfigsIntoContextProvider()
    {
        // Arrange
        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert - verify configs were loaded (by checking the handler completed without errors)
        // The configs are loaded into ContextProvider which is AsyncLocal scoped
        _logger.HasLogContaining(LogLevel.Warning, "no download clients").ShouldBeTrue();
    }

    #endregion

    #region ExecuteInternalAsync Tests

    [Fact]
    public async Task ExecuteInternalAsync_WhenNoDownloadClientsConfigured_LogsWarningAndReturns()
    {
        // Arrange
        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        _logger.HasLogContaining(LogLevel.Warning, "no download clients are configured").ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteInternalAsync_WhenNoFeaturesEnabled_SkipsSeedingLookup()
    {
        // Arrange
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);

        IMockDownloadService mockDownloadService = _fixture.CreateMockDownloadService();
        mockDownloadService.ClientConfig.Returns(client);
        mockDownloadService
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([]);

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        _logger.HasLogContaining(LogLevel.Information, "No seeding downloads found").ShouldBeTrue();
        await mockDownloadService.DidNotReceive().GetSeedingDownloads(Arg.Any<bool>());
    }

    [Fact]
    public async Task ExecuteInternalAsync_WhenNoSeedingDownloadsFound_LogsInfoAndReturns()
    {
        // Arrange
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext);

        var mockDownloadService = _fixture.CreateMockDownloadService();
        mockDownloadService.ClientConfig.Returns(client);
        mockDownloadService
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([]);

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        _logger.HasLogContaining(LogLevel.Information, "No seeding downloads found").ShouldBeTrue();
        await mockDownloadService.Received(1).GetSeedingDownloads(Arg.Any<bool>());
    }

    [Fact]
    public async Task ExecuteInternalAsync_WhenNoSeedingDownloadsFound_OrphanedFilesStillRuns()
    {
        // Arrange
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext, downloadClientId: client.Id);
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, client,
            scanDirectories: [Path.Combine(Path.GetTempPath(), "cleanuparr-tests", Guid.NewGuid().ToString("N"))],
            orphanedDirectory: Path.Combine(Path.GetTempPath(), "cleanuparr-tests", Guid.NewGuid().ToString("N")));

        // Bound to the persisted client, because the orphaned scan matches configs by client id
        IMockDownloadService mockDownloadService = Substitute.For<IMockDownloadService>();
        mockDownloadService.ClientConfig.Returns(client);
        mockDownloadService.LoginAsync().Returns(Task.CompletedTask);
        mockDownloadService.GetSeedingDownloads(Arg.Any<bool>()).Returns([]);
        mockDownloadService.GetAllDownloadsLite().Returns([]);
        mockDownloadService.GetClientClaimedPathsAsync(Arg.Any<IReadOnlyList<IDownloadItem>>())
            .Returns(Task.FromResult<IReadOnlyList<string>>([]));

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        DownloadCleaner sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert - the scan reached its directory loop, so the orphaned pass is not gated on seeding downloads
        _logger.HasLogContaining(LogLevel.Information, "No seeding downloads found").ShouldBeTrue();
        await mockDownloadService.Received(1).GetSeedingDownloads(Arg.Any<bool>());
        _fixture.OrphanedFilesLogger.HasLogContainingAtLeastOnce(LogLevel.Warning, "Scan directory does not exist").ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteInternalAsync_FiltersOutIgnoredDownloads()
    {
        // Arrange
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext);

        // Add ignored download to general config
        var generalConfig = _fixture.DataContext.GeneralConfigs.First();
        generalConfig.IgnoredDownloads = ["ignored-hash"];
        _fixture.DataContext.SaveChanges();

        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("ignored-hash");
        mockTorrent.Name.Returns("Ignored Download");
        mockTorrent.IsIgnored(Arg.Any<List<string>>()).Returns(true);

        var mockDownloadService = _fixture.CreateMockDownloadService();
        mockDownloadService.ClientConfig.Returns(_fixture.DataContext.DownloadClients.First());
        mockDownloadService
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([mockTorrent]);

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        var sut = CreateSut();

        // Act
        await ExecuteWithTimeAdvance(sut);

        // Assert - the download should be skipped
        _logger.HasLogContaining(LogLevel.Debug, "download is ignored").ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteInternalAsync_FiltersOutDownloadsUsedByArrs()
    {
        // Arrange
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext);
        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("arr-download-hash");
        mockTorrent.IsHeldBy(Arg.Any<IReadOnlySet<string>>()).Returns(call => call.Arg<IReadOnlySet<string>>().Contains("arr-download-hash"));
        mockTorrent.Name.Returns("Arr Download");
        mockTorrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);

        var mockDownloadService = _fixture.CreateMockDownloadService();
        mockDownloadService.ClientConfig.Returns(_fixture.DataContext.DownloadClients.First());
        mockDownloadService
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([mockTorrent]);

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        // Setup arr client to return queue record with matching download ID
        var mockArrClient = Substitute.For<IArrClient>();
        _fixture.ArrClientFactory
            .GetClient(Arg.Any<InstanceType>(), Arg.Any<float>())
            .Returns(mockArrClient);

        var queueRecord = new QueueRecord
        {
            Id = 1,
            DownloadId = "arr-download-hash",
            Title = "Test Download",
            Protocol = "torrent"
        };

        _fixture.ArrQueueReader
            .ReadAllAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>())
            .Returns([queueRecord]);

        var sut = CreateSut();

        // Act
        await ExecuteWithTimeAdvance(sut);

        // Assert - the download should be skipped because it's used by an arr
        _logger.HasLogContaining(LogLevel.Debug, "download is used by an arr").ShouldBeTrue();
    }

    [Theory]
    [InlineData(InstanceType.Radarr)]
    [InlineData(InstanceType.Lidarr)]
    [InlineData(InstanceType.Readarr)]
    [InlineData(InstanceType.Whisparr)]
    [InlineData(InstanceType.Sportarr)]
    [InlineData(InstanceType.Chaptarr)]
    public async Task ExecuteInternalAsync_FiltersOutDownloadsUsedByArrInstanceType(InstanceType instanceType)
    {
        DownloadClientConfig downloadClient = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext);
        AddArrInstance(instanceType);

        const string hash = "arr-managed-hash";
        ITorrentItemWrapper torrent = Substitute.For<ITorrentItemWrapper>();
        torrent.DownloadId.Returns(hash);
        torrent.Name.Returns("Arr managed download");
        torrent.Category.Returns("completed");
        torrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        torrent.IsHeldBy(Arg.Any<IReadOnlySet<string>>())
            .Returns(call => call.Arg<IReadOnlySet<string>>().Contains(hash));

        ITorrentItemWrapper unusedTorrent = CreateUnusedTorrent();
        IMockDownloadService downloadService = _fixture.CreateMockDownloadService();
        downloadService.ClientConfig.Returns(downloadClient);
        downloadService.GetSeedingDownloads(Arg.Any<bool>()).Returns([torrent, unusedTorrent]);

        List<ITorrentItemWrapper> cleanedCandidates = [];
        downloadService
            .FilterDownloadsToBeCleaned(
                Arg.Any<List<ITorrentItemWrapper>>(),
                Arg.Any<List<ISeedingRule>>())
            .Returns(call =>
            {
                cleanedCandidates = call.ArgAt<List<ITorrentItemWrapper>>(0);
                return [];
            });

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(downloadService);

        QueueRecord record = new()
        {
            Id = 1,
            DownloadId = hash,
            Title = "Arr managed download",
            Protocol = "torrent",
            SeriesId = 1,
            EpisodeId = 1,
            MovieId = 1,
            AlbumId = 1,
            BookId = 1,
        };
        _fixture.ArrQueueReader
            .ReadAllAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>())
            .Returns([record]);

        DownloadCleaner sut = CreateSut();

        await ExecuteWithTimeAdvance(sut);

        cleanedCandidates.ShouldHaveSingleItem().DownloadId.ShouldBe("unused-hash");
    }

    [Fact]
    public async Task ExecuteInternalAsync_FiltersOutDownloadsClaimedByLazyLibrarian()
    {
        DownloadClientConfig downloadClient = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext);
        TestDataContextFactory.AddLazyLibrarianInstance(_fixture.DataContext);

        const string hash = "lazylibrarian-managed-hash";
        _fixture.LazyLibrarianService
            .GetClaimedHashesAsync(Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>([hash]));

        ITorrentItemWrapper torrent = Substitute.For<ITorrentItemWrapper>();
        torrent.DownloadId.Returns(hash);
        torrent.Name.Returns("LazyLibrarian managed download");
        torrent.Category.Returns("completed");
        torrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        torrent.IsHeldBy(Arg.Any<IReadOnlySet<string>>())
            .Returns(call => call.Arg<IReadOnlySet<string>>().Contains(hash));

        ITorrentItemWrapper unusedTorrent = CreateUnusedTorrent();
        IMockDownloadService downloadService = _fixture.CreateMockDownloadService();
        downloadService.ClientConfig.Returns(downloadClient);
        downloadService.GetSeedingDownloads(Arg.Any<bool>()).Returns([torrent, unusedTorrent]);

        List<ITorrentItemWrapper> cleanedCandidates = [];
        downloadService
            .FilterDownloadsToBeCleaned(
                Arg.Any<List<ITorrentItemWrapper>>(),
                Arg.Any<List<ISeedingRule>>())
            .Returns(call =>
            {
                cleanedCandidates = call.ArgAt<List<ITorrentItemWrapper>>(0);
                return [];
            });

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(downloadService);

        DownloadCleaner sut = CreateSut();

        await ExecuteWithTimeAdvance(sut);

        cleanedCandidates.ShouldHaveSingleItem().DownloadId.ShouldBe("unused-hash");
    }

    private static ITorrentItemWrapper CreateUnusedTorrent()
    {
        ITorrentItemWrapper torrent = Substitute.For<ITorrentItemWrapper>();
        torrent.DownloadId.Returns("unused-hash");
        torrent.Name.Returns("Unused download");
        torrent.Category.Returns("completed");
        torrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        torrent.IsHeldBy(Arg.Any<IReadOnlySet<string>>()).Returns(false);
        return torrent;
    }

    private void AddArrInstance(InstanceType instanceType)
    {
        switch (instanceType)
        {
            case InstanceType.Radarr:
                TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
                break;
            case InstanceType.Lidarr:
                TestDataContextFactory.AddLidarrInstance(_fixture.DataContext);
                break;
            case InstanceType.Readarr:
                TestDataContextFactory.AddReadarrInstance(_fixture.DataContext);
                break;
            case InstanceType.Whisparr:
                TestDataContextFactory.AddWhisparrInstance(_fixture.DataContext);
                break;
            case InstanceType.Sportarr:
                TestDataContextFactory.AddSportarrInstance(_fixture.DataContext);
                break;
            case InstanceType.Chaptarr:
                TestDataContextFactory.AddChaptarrInstance(_fixture.DataContext);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(instanceType), instanceType, null);
        }
    }

    [Fact]
    public async Task ExecuteInternalAsync_ProcessesAllArrConfigs()
    {
        // Arrange
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext);
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);
        TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        // Need at least one download for arr processing to occur
        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("test-hash");
        mockTorrent.Name.Returns("Test Download");
        mockTorrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        mockTorrent.Category.Returns("completed");

        var mockDownloadService = _fixture.CreateMockDownloadService();
        mockDownloadService.ClientConfig.Returns(_fixture.DataContext.DownloadClients.First());
        mockDownloadService
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([mockTorrent]);
        mockDownloadService
            .FilterDownloadsToBeCleaned(
                Arg.Any<List<ITorrentItemWrapper>>(),
                Arg.Any<List<ISeedingRule>>()
            )
            .Returns([]);

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        var mockArrClient = Substitute.For<IArrClient>();
        _fixture.ArrClientFactory
            .GetClient(Arg.Any<InstanceType>(), Arg.Any<float>())
            .Returns(mockArrClient);

        _fixture.ArrQueueReader
            .ReadAllAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>())
            .Returns([]);

        var sut = CreateSut();

        // Act
        await ExecuteWithTimeAdvance(sut);

        // Assert - both instances should be processed
        _fixture.ArrClientFactory.Received(1).GetClient(InstanceType.Sonarr, Arg.Any<float>());
        _fixture.ArrClientFactory.Received(1).GetClient(InstanceType.Radarr, Arg.Any<float>());
    }

    #endregion

    #region ChangeUnlinkedCategoriesAsync Tests

    [Fact]
    public async Task ChangeUnlinkedCategoriesAsync_WhenIgnoredRootDirsConfigured_PopulatesFileCountsOnce()
    {
        // Arrange
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddUnlinkedConfig(_fixture.DataContext,
            ignoredRootDirs: ["/media/library"]);

        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("test-hash");
        mockTorrent.Name.Returns("Test Download");
        mockTorrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        mockTorrent.Category.Returns("completed");

        var dbClient = _fixture.DataContext.DownloadClients.First();
        var mockDownloadService = _fixture.CreateMockDownloadService();
        mockDownloadService.ClientConfig.Returns(dbClient);
        mockDownloadService
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([mockTorrent]);
        mockDownloadService
            .FilterDownloadsToChangeCategory(
                Arg.Any<List<ITorrentItemWrapper>>(),
                Arg.Any<UnlinkedConfig>()
            )
            .Returns([mockTorrent]);
        mockDownloadService
            .CreateCategoryAsync(Arg.Any<string>())
            .Returns(Task.CompletedTask);
        mockDownloadService
            .GetHardLinkScanItemsAsync(Arg.Any<ITorrentItemWrapper>())
            .Returns(Task.FromResult<IEnumerable<(string FilePath, HardLinkScanAction Action)>?>(null));

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        var sut = CreateSut();

        // Act
        await ExecuteWithTimeAdvance(sut);

        // Assert - PopulateFileCounts should be called exactly once
        _fixture.HardLinkFileService.Received(1)
            .PopulateFileCounts(Arg.Is<IEnumerable<string>>(dirs => dirs.Contains("/media/library")));
    }

    [Fact]
    public async Task ChangeUnlinkedCategoriesAsync_WhenNoIgnoredRootDirsConfigured_DoesNotPopulateFileCounts()
    {
        // Arrange
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddUnlinkedConfig(_fixture.DataContext,
            ignoredRootDirs: []);

        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("test-hash");
        mockTorrent.Name.Returns("Test Download");
        mockTorrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        mockTorrent.Category.Returns("completed");

        var dbClient = _fixture.DataContext.DownloadClients.First();
        var mockDownloadService = _fixture.CreateMockDownloadService();
        mockDownloadService.ClientConfig.Returns(dbClient);
        mockDownloadService
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([mockTorrent]);
        mockDownloadService
            .FilterDownloadsToChangeCategory(
                Arg.Any<List<ITorrentItemWrapper>>(),
                Arg.Any<UnlinkedConfig>()
            )
            .Returns([mockTorrent]);
        mockDownloadService
            .CreateCategoryAsync(Arg.Any<string>())
            .Returns(Task.CompletedTask);
        mockDownloadService
            .GetHardLinkScanItemsAsync(Arg.Any<ITorrentItemWrapper>())
            .Returns(Task.FromResult<IEnumerable<(string FilePath, HardLinkScanAction Action)>?>(null));

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        var sut = CreateSut();

        // Act
        await ExecuteWithTimeAdvance(sut);

        // Assert - PopulateFileCounts should not be called
        _fixture.HardLinkFileService.DidNotReceive()
            .PopulateFileCounts(Arg.Any<IEnumerable<string>>());
    }

    [Fact]
    public async Task ChangeUnlinkedCategoriesAsync_WithMultipleDownloadClients_PopulatesFileCountsPerClient()
    {
        // Arrange
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext, "Client 1");
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext, "Client 2");

        // Add unlinked config for each client
        List<DownloadClientConfig> clients = _fixture.DataContext.DownloadClients.ToList();
        foreach (var client in clients)
        {
            _fixture.DataContext.UnlinkedConfigs.Add(new UnlinkedConfig
            {
                Id = Guid.NewGuid(),
                DownloadClientConfigId = client.Id,
                Enabled = true,
                TargetCategory = "unlinked",
                Categories = ["completed"],
                IgnoredRootDirs = ["/media/library"]
            });
        }
        _fixture.DataContext.SaveChanges();

        var mockTorrent1 = Substitute.For<ITorrentItemWrapper>();
        mockTorrent1.DownloadId.Returns("test-hash-1");
        mockTorrent1.Name.Returns("Test Download 1");
        mockTorrent1.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        mockTorrent1.Category.Returns("completed");

        var mockTorrent2 = Substitute.For<ITorrentItemWrapper>();
        mockTorrent2.DownloadId.Returns("test-hash-2");
        mockTorrent2.Name.Returns("Test Download 2");
        mockTorrent2.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        mockTorrent2.Category.Returns("completed");

        var mockDownloadService1 = _fixture.CreateMockDownloadService("Client 1");
        mockDownloadService1.ClientConfig.Returns(clients[0]);
        mockDownloadService1
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([mockTorrent1]);
        mockDownloadService1
            .FilterDownloadsToChangeCategory(
                Arg.Any<List<ITorrentItemWrapper>>(),
                Arg.Any<UnlinkedConfig>()
            )
            .Returns([mockTorrent1]);
        mockDownloadService1
            .CreateCategoryAsync(Arg.Any<string>())
            .Returns(Task.CompletedTask);
        mockDownloadService1
            .GetHardLinkScanItemsAsync(Arg.Any<ITorrentItemWrapper>())
            .Returns(Task.FromResult<IEnumerable<(string FilePath, HardLinkScanAction Action)>?>(null));

        var mockDownloadService2 = _fixture.CreateMockDownloadService("Client 2");
        mockDownloadService2.ClientConfig.Returns(clients[1]);
        mockDownloadService2
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([mockTorrent2]);
        mockDownloadService2
            .FilterDownloadsToChangeCategory(
                Arg.Any<List<ITorrentItemWrapper>>(),
                Arg.Any<UnlinkedConfig>()
            )
            .Returns([mockTorrent2]);
        mockDownloadService2
            .CreateCategoryAsync(Arg.Any<string>())
            .Returns(Task.CompletedTask);
        mockDownloadService2
            .GetHardLinkScanItemsAsync(Arg.Any<ITorrentItemWrapper>())
            .Returns(Task.FromResult<IEnumerable<(string FilePath, HardLinkScanAction Action)>?>(null));

        var callCount = 0;
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(ci =>
            {
                callCount++;
                return callCount == 1 ? mockDownloadService1 : mockDownloadService2;
            });

        var sut = CreateSut();

        // Act
        await ExecuteWithTimeAdvance(sut);

        // Assert - PopulateFileCounts is called once per client with ignored root dirs
        _fixture.HardLinkFileService.Received(2)
            .PopulateFileCounts(Arg.Any<IEnumerable<string>>());

        // Verify both clients had their files scanned
        await mockDownloadService1.Received(1)
            .GetHardLinkScanItemsAsync(Arg.Any<ITorrentItemWrapper>());
        await mockDownloadService2.Received(1)
            .GetHardLinkScanItemsAsync(Arg.Any<ITorrentItemWrapper>());
    }

    [Fact]
    public async Task ExecuteInternalAsync_WhenUnlinkedEnabled_EvaluatesDownloadsForHardlinks()
    {
        // Arrange
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddUnlinkedConfig(_fixture.DataContext);

        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("test-hash");
        mockTorrent.Name.Returns("Test Download");
        mockTorrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        mockTorrent.Category.Returns("completed");

        var dbClient = _fixture.DataContext.DownloadClients.First();
        var mockDownloadService = _fixture.CreateMockDownloadService();
        mockDownloadService.ClientConfig.Returns(dbClient);
        mockDownloadService
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([mockTorrent]);
        mockDownloadService
            .FilterDownloadsToChangeCategory(
                Arg.Any<List<ITorrentItemWrapper>>(),
                Arg.Any<UnlinkedConfig>()
            )
            .Returns([mockTorrent]);
        mockDownloadService
            .CreateCategoryAsync(Arg.Any<string>())
            .Returns(Task.CompletedTask);
        mockDownloadService
            .GetHardLinkScanItemsAsync(Arg.Any<ITorrentItemWrapper>())
            .Returns(Task.FromResult<IEnumerable<(string FilePath, HardLinkScanAction Action)>?>(null));

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        var sut = CreateSut();

        // Act
        await ExecuteWithTimeAdvance(sut);

        // Assert
        _fixture.UnlinkedLogger.HasLogContaining(LogLevel.Information, "Evaluating").ShouldBeTrue();
    }

    #endregion

    #region DeadTorrentCapability Tests

    [Fact]
    public async Task ExecuteInternalAsync_WhenClientLacksDeadTorrentCapability_SkipsDeadTorrentButStillProcessesUnlinked()
    {
        // Arrange
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext, typeName: DownloadClientTypeName.rTorrent);
        TestDataContextFactory.AddUnlinkedConfig(_fixture.DataContext);

        ITorrentItemWrapper mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("test-hash");
        mockTorrent.Name.Returns("Test Download");
        mockTorrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        mockTorrent.Category.Returns("completed");

        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();

        // rTorrent shape: unlinked-capable, no seeder count.
        ISeedingCleanupCapable mockDownloadService = Substitute.For<ISeedingCleanupCapable, IUnlinkedCapable, IUnlinkedFilterCapable>();
        IUnlinkedCapable mockDownloadServiceAsUnlinked = (IUnlinkedCapable)mockDownloadService;
        IUnlinkedFilterCapable mockDownloadServiceAsFilter = (IUnlinkedFilterCapable)mockDownloadService;
        mockDownloadService.ClientConfig.Returns(dbClient);
        mockDownloadService.LoginAsync().Returns(Task.CompletedTask);
        mockDownloadService.GetSeedingDownloads(Arg.Any<bool>()).Returns([mockTorrent]);
        mockDownloadServiceAsFilter
            .FilterDownloadsToChangeCategory(Arg.Any<List<ITorrentItemWrapper>>(), Arg.Any<UnlinkedConfig>())
            .Returns([mockTorrent]);
        mockDownloadServiceAsUnlinked.CreateCategoryAsync(Arg.Any<string>()).Returns(Task.CompletedTask);
        mockDownloadServiceAsUnlinked
            .GetHardLinkScanItemsAsync(Arg.Any<ITorrentItemWrapper>())
            .Returns(Task.FromResult<IEnumerable<(string FilePath, HardLinkScanAction Action)>?>(null));

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        DownloadCleaner sut = CreateSut();

        // Act
        await ExecuteWithTimeAdvance(sut);

        // Assert - dead-torrent detection is skipped, unlinked processing still runs
        await _fixture.DeadTorrentService.DidNotReceiveWithAnyArgs().ProcessAsync(default!, default!, default!);
        _fixture.UnlinkedLogger.HasLogContaining(LogLevel.Information, "Evaluating").ShouldBeTrue();
    }

    #endregion

    #region CleanDownloadsAsync Tests

    [Fact]
    public async Task ExecuteInternalAsync_WhenCategoriesConfigured_EvaluatesDownloadsForCleaning()
    {
        // Arrange
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext, "completed", 1.0, 60);

        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("test-hash");
        mockTorrent.Name.Returns("Test Download");
        mockTorrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        mockTorrent.Category.Returns("completed");

        var dbClient = _fixture.DataContext.DownloadClients.First();
        var mockDownloadService = _fixture.CreateMockDownloadService();
        mockDownloadService.ClientConfig.Returns(dbClient);
        mockDownloadService
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([mockTorrent]);
        mockDownloadService
            .FilterDownloadsToBeCleaned(
                Arg.Any<List<ITorrentItemWrapper>>(),
                Arg.Any<List<ISeedingRule>>()
            )
            .Returns([mockTorrent]);

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        var sut = CreateSut();

        // Act
        await ExecuteWithTimeAdvance(sut);

        // Assert
        _fixture.SeedingRulesLogger.HasLogContaining(LogLevel.Information, "Evaluating").ShouldBeTrue();
    }

    #endregion

    #region ProcessInstanceAsync Tests

    [Fact]
    public async Task ProcessInstanceAsync_CollectsDownloadIdsFromArrQueue()
    {
        // Arrange
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext);
        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        // Need at least one download for arr processing to occur
        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("test-hash");
        mockTorrent.Name.Returns("Test Download");
        mockTorrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        mockTorrent.Category.Returns("completed");

        var mockDownloadService = _fixture.CreateMockDownloadService();
        mockDownloadService.ClientConfig.Returns(_fixture.DataContext.DownloadClients.First());
        mockDownloadService
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([mockTorrent]);
        mockDownloadService
            .FilterDownloadsToBeCleaned(
                Arg.Any<List<ITorrentItemWrapper>>(),
                Arg.Any<List<ISeedingRule>>()
            )
            .Returns([]);

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        var mockArrClient = Substitute.For<IArrClient>();
        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var queueRecords = new List<QueueRecord>
        {
            new() { Id = 1, DownloadId = "hash1", Title = "Download 1", Protocol = "torrent" },
            new() { Id = 2, DownloadId = "hash2", Title = "Download 2", Protocol = "torrent" }
        };

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Is<ArrInstance>(i => i.Id == sonarrInstance.Id))
            .Returns(queueRecords);

        var sut = CreateSut();

        // Act
        await ExecuteWithTimeAdvance(sut);

        // Assert - verify the reader was called
        await _fixture.ArrQueueReader.Received(1).ReadAllAsync(mockArrClient, Arg.Is<ArrInstance>(i => i.Id == sonarrInstance.Id));
    }

    #endregion

    #region Error Handling Tests

    [Fact]
    public async Task ExecuteInternalAsync_WhenDownloadServiceFails_LogsErrorAndContinues()
    {
        // Arrange
        DownloadClientConfig failingClient = TestDataContextFactory.AddDownloadClient(_fixture.DataContext, "Failing Client");
        DownloadClientConfig workingClient = TestDataContextFactory.AddDownloadClient(_fixture.DataContext, "Working Client");
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext, downloadClientId: failingClient.Id);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext, downloadClientId: workingClient.Id);

        var failingService = _fixture.CreateMockDownloadService("Failing Client");
        failingService.ClientConfig.Returns(failingClient);
        failingService
            .GetSeedingDownloads(Arg.Any<bool>())
            .ThrowsAsync(new Exception("Connection failed"));

        var workingService = _fixture.CreateMockDownloadService("Working Client");
        workingService.ClientConfig.Returns(workingClient);
        workingService
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([]);

        var callCount = 0;
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(ci =>
            {
                callCount++;
                return callCount == 1 ? failingService : workingService;
            });

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        _logger.HasLogContaining(LogLevel.Error, "Failed to get seeding downloads").ShouldBeTrue();
        await workingService.Received(1).GetSeedingDownloads(Arg.Any<bool>());
    }

    [Fact]
    public async Task ExecuteInternalAsync_WhenFirstClientFails_SecondClientIsStillProcessed()
    {
        const string hash = "working-hash";
        ITorrentItemWrapper torrent = Substitute.For<ITorrentItemWrapper>();
        torrent.DownloadId.Returns(hash);
        torrent.Name.Returns("Working download");
        torrent.Category.Returns("completed");
        torrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        torrent.IsHeldBy(Arg.Any<IReadOnlySet<string>>()).Returns(false);

        int listings = 0;
        List<ITorrentItemWrapper> cleanedCandidates = [];
        Dictionary<Guid, IDownloadService> services = [];

        foreach (string name in new[] { "Client A", "Client B" })
        {
            DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext, name: name);
            QBitSeedingRule seedingRule = TestDataContextFactory.AddSeedingRule(_fixture.DataContext);
            seedingRule.DownloadClientConfigId = client.Id;
            _fixture.DataContext.SaveChanges();

            IMockDownloadService service = _fixture.CreateMockDownloadService(name);
            service.ClientConfig.Returns(client);

            // The job reads clients in no fixed order, so the first one it asks fails.
            service.GetSeedingDownloads(Arg.Any<bool>()).Returns(_ => ++listings == 1
                ? Task.FromException<List<ITorrentItemWrapper>>(new Exception("connection refused"))
                : Task.FromResult<List<ITorrentItemWrapper>>([torrent]));
            service
                .FilterDownloadsToBeCleaned(
                    Arg.Any<List<ITorrentItemWrapper>>(),
                    Arg.Any<List<ISeedingRule>>())
                .Returns(call =>
                {
                    cleanedCandidates.AddRange(call.ArgAt<List<ITorrentItemWrapper>>(0));
                    return [];
                });
            services[client.Id] = service;
        }

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(call => services[call.Arg<DownloadClientConfig>().Id]);

        DownloadCleaner sut = CreateSut();

        await ExecuteWithTimeAdvance(sut);

        listings.ShouldBe(2);
        cleanedCandidates.Count.ShouldBe(1);
        cleanedCandidates[0].DownloadId.ShouldBe(hash);
    }

    [Fact]
    public async Task ChangeUnlinkedCategoriesAsync_WhenFilterDownloadsThrows_LogsErrorAndContinues()
    {
        // Arrange
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddUnlinkedConfig(_fixture.DataContext);

        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("test-hash");
        mockTorrent.Name.Returns("Test Download");
        mockTorrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        mockTorrent.Category.Returns("completed");

        var dbClient = _fixture.DataContext.DownloadClients.First();
        var mockDownloadService = _fixture.CreateMockDownloadService();
        mockDownloadService.ClientConfig.Returns(dbClient);
        mockDownloadService
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([mockTorrent]);
        mockDownloadService
            .FilterDownloadsToChangeCategory(
                Arg.Any<List<ITorrentItemWrapper>>(),
                Arg.Any<UnlinkedConfig>()
            )
            .Throws(new Exception("Filter failed"));

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        var sut = CreateSut();

        // Act
        await ExecuteWithTimeAdvance(sut);

        // Assert
        _fixture.UnlinkedLogger.HasLogContaining(LogLevel.Error, "Failed to process unlinked downloads for").ShouldBeTrue();
    }

    [Fact]
    public async Task ChangeUnlinkedCategoriesAsync_WhenCreateCategoryThrows_LogsErrorAndContinues()
    {
        // Arrange
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddUnlinkedConfig(_fixture.DataContext);

        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("test-hash");
        mockTorrent.Name.Returns("Test Download");
        mockTorrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        mockTorrent.Category.Returns("completed");

        var dbClient = _fixture.DataContext.DownloadClients.First();
        var mockDownloadService = _fixture.CreateMockDownloadService();
        mockDownloadService.ClientConfig.Returns(dbClient);
        mockDownloadService
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([mockTorrent]);
        mockDownloadService
            .FilterDownloadsToChangeCategory(
                Arg.Any<List<ITorrentItemWrapper>>(),
                Arg.Any<UnlinkedConfig>()
            )
            .Returns([mockTorrent]);
        mockDownloadService
            .CreateCategoryAsync(Arg.Any<string>())
            .ThrowsAsync(new Exception("Create category failed"));

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        var sut = CreateSut();

        // Act
        await ExecuteWithTimeAdvance(sut);

        // Assert
        _fixture.UnlinkedLogger.HasLogContaining(LogLevel.Error, "Failed to create category").ShouldBeTrue();
    }

    [Fact]
    public async Task ChangeUnlinkedCategoriesAsync_WhenChangeCategoryThrows_LogsErrorAndContinues()
    {
        // Arrange
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddUnlinkedConfig(_fixture.DataContext);

        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("test-hash");
        mockTorrent.Name.Returns("Test Download");
        mockTorrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        mockTorrent.Category.Returns("completed");

        var dbClient = _fixture.DataContext.DownloadClients.First();
        var mockDownloadService = _fixture.CreateMockDownloadService();
        mockDownloadService.ClientConfig.Returns(dbClient);
        mockDownloadService
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([mockTorrent]);
        mockDownloadService
            .FilterDownloadsToChangeCategory(
                Arg.Any<List<ITorrentItemWrapper>>(),
                Arg.Any<UnlinkedConfig>()
            )
            .Returns([mockTorrent]);
        mockDownloadService
            .CreateCategoryAsync(Arg.Any<string>())
            .Returns(Task.CompletedTask);
        mockDownloadService
            .GetHardLinkScanItemsAsync(Arg.Any<ITorrentItemWrapper>())
            .Returns([]);
        _fixture.DryRunInterceptor
            .InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .ThrowsAsync(new Exception("Change category failed"));

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        var sut = CreateSut();

        // Act
        await ExecuteWithTimeAdvance(sut);

        // Assert
        _fixture.UnlinkedLogger.HasLogContaining(LogLevel.Error, "Failed to process unlinked downloads for").ShouldBeTrue();
    }

    [Fact]
    public async Task CleanDownloadsAsync_WhenFilterDownloadsThrows_LogsErrorAndContinues()
    {
        // Arrange
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext);

        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("test-hash");
        mockTorrent.Name.Returns("Test Download");
        mockTorrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        mockTorrent.Category.Returns("completed");

        var dbClient = _fixture.DataContext.DownloadClients.First();
        var mockDownloadService = _fixture.CreateMockDownloadService();
        mockDownloadService.ClientConfig.Returns(dbClient);
        mockDownloadService
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([mockTorrent]);
        mockDownloadService
            .FilterDownloadsToBeCleaned(
                Arg.Any<List<ITorrentItemWrapper>>(),
                Arg.Any<List<ISeedingRule>>()
            )
            .Throws(new Exception("Filter failed"));

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        var sut = CreateSut();

        // Act
        await ExecuteWithTimeAdvance(sut);

        // Assert
        _fixture.SeedingRulesLogger.HasLogContaining(LogLevel.Error, "Failed to clean downloads for").ShouldBeTrue();
    }

    [Fact]
    public async Task CleanDownloadsAsync_WhenCleanDownloadsThrows_LogsErrorAndContinues()
    {
        // Arrange
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext);

        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("test-hash");
        mockTorrent.Name.Returns("Test Download");
        mockTorrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        mockTorrent.Category.Returns("completed");

        var dbClient = _fixture.DataContext.DownloadClients.First();
        var mockDownloadService = _fixture.CreateMockDownloadService();
        mockDownloadService.ClientConfig.Returns(dbClient);
        mockDownloadService
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([mockTorrent]);
        mockDownloadService
            .FilterDownloadsToBeCleaned(
                Arg.Any<List<ITorrentItemWrapper>>(),
                Arg.Any<List<ISeedingRule>>()
            )
            .Returns([mockTorrent]);
        _fixture.SeedingRuleEvaluator
            .GetMatchingRule(Arg.Any<ITorrentItemWrapper>(), Arg.Any<IEnumerable<ISeedingRule>>())
            .Throws(new Exception("Clean failed"));

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        var sut = CreateSut();

        // Act
        await ExecuteWithTimeAdvance(sut);

        // Assert
        _fixture.SeedingRulesLogger.HasLogContaining(LogLevel.Error, "Failed to clean downloads for").ShouldBeTrue();
    }

    [Fact]
    public async Task ProcessArrConfigAsync_WhenArrQueueReaderThrows_LogsErrorAndRethrows()
    {
        // Arrange - DownloadCleaner calls ProcessArrConfigAsync with throwOnFailure=true
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext);
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("test-hash");
        mockTorrent.Name.Returns("Test Download");
        mockTorrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        mockTorrent.Category.Returns("completed");

        var mockDownloadService = _fixture.CreateMockDownloadService();
        mockDownloadService.ClientConfig.Returns(_fixture.DataContext.DownloadClients.First());
        mockDownloadService
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([mockTorrent]);
        mockDownloadService
            .FilterDownloadsToBeCleaned(
                Arg.Any<List<ITorrentItemWrapper>>(),
                Arg.Any<List<ISeedingRule>>()
            )
            .Returns([]);

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        var mockArrClient = Substitute.For<IArrClient>();
        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        // Make the arr queue reader throw an exception
        _fixture.ArrQueueReader
            .ReadAllAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>())
            .ThrowsAsync(new InvalidOperationException("Arr connection failed"));

        var sut = CreateSut();

        // Act & Assert - exception should propagate since throwOnFailure=true
        // Need to advance time for the delay to pass before the exception is thrown
        var task = sut.ExecuteAsync();
        _fixture.TimeProvider.Advance(TimeSpan.FromSeconds(10));
        var exception = await Should.ThrowAsync<InvalidOperationException>(() => task);
        exception.Message.ShouldBe("Arr connection failed");

        // Verify error was logged
        _logger.HasLogContaining(LogLevel.Error, "failed to process").ShouldBeTrue();
    }

    #endregion

    #region Per-Client Config Tests

    [Fact]
    public async Task ExecuteInternalAsync_ClientWithNoSeedingRules_SkipsCleanup()
    {
        // Arrange
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddUnlinkedConfig(_fixture.DataContext, enabled: true);

        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("test-hash");
        mockTorrent.Name.Returns("Test Download");
        mockTorrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        mockTorrent.Category.Returns("completed");

        IMockDownloadService mockDownloadService = _fixture.CreateMockDownloadService();
        mockDownloadService.ClientConfig.Returns(client);
        mockDownloadService
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([mockTorrent]);

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        var sut = CreateSut();

        // Act
        await ExecuteWithTimeAdvance(sut);

        // Assert - no download is evaluated against rules
        await mockDownloadService.Received(1).GetSeedingDownloads(Arg.Any<bool>());
        _fixture.SeedingRuleEvaluator.DidNotReceiveWithAnyArgs()
            .GetMatchingRule(default!, default!);
    }

    [Fact]
    public async Task ExecuteInternalAsync_ClientWithDisabledUnlinkedConfig_SkipsUnlinkedProcessing()
    {
        // Arrange
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddUnlinkedConfig(_fixture.DataContext, enabled: false);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext);

        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("test-hash");
        mockTorrent.Name.Returns("Test Download");
        mockTorrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        mockTorrent.Category.Returns("completed");

        var dbClient = _fixture.DataContext.DownloadClients.First();
        var mockDownloadService = _fixture.CreateMockDownloadService();
        mockDownloadService.ClientConfig.Returns(dbClient);
        mockDownloadService
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([mockTorrent]);

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        var sut = CreateSut();

        // Act
        await ExecuteWithTimeAdvance(sut);

        // Assert - FilterDownloadsToChangeCategory should never be called
        await mockDownloadService.Received(1).GetSeedingDownloads(Arg.Any<bool>());
        mockDownloadService.DidNotReceive()
            .FilterDownloadsToChangeCategory(
                Arg.Any<List<ITorrentItemWrapper>>(),
                Arg.Any<UnlinkedConfig>()
            );
    }

    [Fact]
    public async Task ExecuteInternalAsync_UnlinkedEnabledButNoCategories_LogsWarning()
    {
        // Arrange
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddUnlinkedConfig(_fixture.DataContext, enabled: true, categories: []);

        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("test-hash");
        mockTorrent.Name.Returns("Test Download");
        mockTorrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        mockTorrent.Category.Returns("completed");

        var dbClient = _fixture.DataContext.DownloadClients.First();
        var mockDownloadService = _fixture.CreateMockDownloadService();
        mockDownloadService.ClientConfig.Returns(dbClient);
        mockDownloadService
            .GetSeedingDownloads(Arg.Any<bool>())
            .Returns([mockTorrent]);

        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        var sut = CreateSut();

        // Act
        await ExecuteWithTimeAdvance(sut);

        // Assert - should log warning about no categories
        _fixture.UnlinkedLogger.HasLogContaining(LogLevel.Warning, "no categories are configured").ShouldBeTrue();
    }

    #endregion

    #region Cancellation Tests

    private static ITorrentItemWrapper CreateCancellableTorrent(string downloadId)
    {
        ITorrentItemWrapper torrent = Substitute.For<ITorrentItemWrapper>();
        torrent.DownloadId.Returns(downloadId);
        torrent.Name.Returns(downloadId);
        torrent.Category.Returns("completed");
        torrent.Ratio.Returns(2.0);
        torrent.SeedingTimeSeconds.Returns(36000);
        torrent.SeederCount.Returns(10);
        torrent.IsIgnored(Arg.Any<List<string>>()).Returns(false);
        torrent.IsHeldBy(Arg.Any<IReadOnlySet<string>>()).Returns(false);
        torrent.IsStopped.Returns(false);
        return torrent;
    }

    private (IMockDownloadService Service, ITorrentItemWrapper First, ITorrentItemWrapper Second) SetupCancellableCleanup()
    {
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        QBitSeedingRule rule = TestDataContextFactory.AddSeedingRule(_fixture.DataContext);

        ITorrentItemWrapper first = CreateCancellableTorrent("first-hash");
        ITorrentItemWrapper second = CreateCancellableTorrent("second-hash");

        _fixture.SeedingRuleEvaluator
            .GetMatchingRule(Arg.Any<ITorrentItemWrapper>(), Arg.Any<IEnumerable<ISeedingRule>>())
            .Returns(rule);
        _fixture.DryRunInterceptor
            .InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .Returns(ci => ci.ArgAt<Func<Task>>(0).Invoke());

        IMockDownloadService service = _fixture.CreateMockDownloadService();
        service.ClientConfig.Returns(_fixture.DataContext.DownloadClients.First());
        service.GetSeedingDownloads(Arg.Any<bool>()).Returns([first, second]);
        service.FilterDownloadsToBeCleaned(Arg.Any<List<ITorrentItemWrapper>>(), Arg.Any<List<ISeedingRule>>())
            .Returns([first, second]);
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(service);

        return (service, first, second);
    }

    [Fact]
    public async Task ExecuteAsync_CancelledDuringFirstTorrent_CompletesFirstAndSkipsSecond()
    {
        (IMockDownloadService service, ITorrentItemWrapper first, ITorrentItemWrapper second) = SetupCancellableCleanup();
        using CancellationTokenSource cts = new();

        service.DeleteDownload(Arg.Any<ITorrentItemWrapper>(), Arg.Any<bool>())
            .Returns(ci =>
            {
                if (ReferenceEquals(ci.ArgAt<ITorrentItemWrapper>(0), first))
                {
                    cts.Cancel();
                }

                return Task.CompletedTask;
            });

        var sut = CreateSut();
        Task execute = sut.ExecuteAsync(cts.Token);

        _fixture.TimeProvider.Advance(TimeSpan.FromSeconds(10));
        await Should.ThrowAsync<OperationCanceledException>(() => execute);

        await service.Received(1).DeleteDownload(first, Arg.Any<bool>());
        await service.DidNotReceive().DeleteDownload(second, Arg.Any<bool>());
    }

    [Fact]
    public async Task ExecuteAsync_TimeoutOnFirstTorrent_StillProcessesSecond()
    {
        (IMockDownloadService service, ITorrentItemWrapper first, ITorrentItemWrapper second) = SetupCancellableCleanup();

        service.DeleteDownload(Arg.Any<ITorrentItemWrapper>(), Arg.Any<bool>())
            .Returns(ci =>
            {
                if (ReferenceEquals(ci.ArgAt<ITorrentItemWrapper>(0), first))
                {
                    return Task.FromException(new TaskCanceledException("http timeout"));
                }

                return Task.CompletedTask;
            });

        var sut = CreateSut();

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        await service.Received(1).DeleteDownload(first, Arg.Any<bool>());
        await service.Received(1).DeleteDownload(second, Arg.Any<bool>());
    }

    [Fact]
    public async Task ExecuteAsync_PendingQueueRead_CancelsAtOnceWithoutLoggingArrError()
    {
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext);
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        ITorrentItemWrapper torrent = CreateCancellableTorrent("pending-read-hash");
        IMockDownloadService service = _fixture.CreateMockDownloadService();
        service.ClientConfig.Returns(_fixture.DataContext.DownloadClients.First());
        service.GetSeedingDownloads(Arg.Any<bool>()).Returns([torrent]);
        service.FilterDownloadsToBeCleaned(
                Arg.Any<List<ITorrentItemWrapper>>(),
                Arg.Any<List<ISeedingRule>>())
            .Returns([]);
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(service);

        IArrClient arrClient = Substitute.For<IArrClient>();
        _fixture.ArrClientFactory.GetClient(InstanceType.Sonarr, Arg.Any<float>()).Returns(arrClient);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<QueueListResponse> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        arrClient.GetQueueItemsAsync(Arg.Any<ArrInstance>(), Arg.Any<int>()).Returns(_ =>
        {
            started.SetResult();
            return pending.Task;
        });

        var sut = CreateSut(new ArrQueueReader(Substitute.For<ILogger<ArrQueueReader>>()));
        using CancellationTokenSource cts = new();
        Task execute = sut.ExecuteAsync(cts.Token);
        _fixture.TimeProvider.Advance(TimeSpan.FromSeconds(10));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => execute.WaitAsync(TimeSpan.FromSeconds(30)));
        _logger.HasNoLogContaining(LogLevel.Error, "failed to process").ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_PendingLogin_CancelsAtOnceWithoutLoggingClientError()
    {
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext);

        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IMockDownloadService service = _fixture.CreateMockDownloadService();
        service.LoginAsync().Returns(_ =>
        {
            started.SetResult();
            return pending.Task;
        });
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(service);

        DownloadCleaner sut = CreateSut();
        using CancellationTokenSource cts = new();
        Task execute = sut.ExecuteAsync(cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => execute.WaitAsync(TimeSpan.FromSeconds(30)));
        _logger.HasNoLogContaining(LogLevel.Error, "Failed to get seeding downloads").ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_PendingSeedingDownloadsRead_CancelsAtOnceWithoutDeleting()
    {
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext);

        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<List<ITorrentItemWrapper>> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IMockDownloadService service = _fixture.CreateMockDownloadService();
        service.ClientConfig.Returns(_fixture.DataContext.DownloadClients.First());
        service.GetSeedingDownloads(Arg.Any<bool>()).Returns(_ =>
        {
            started.SetResult();
            return pending.Task;
        });
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(service);

        DownloadCleaner sut = CreateSut();
        using CancellationTokenSource cts = new();
        Task execute = sut.ExecuteAsync(cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => execute.WaitAsync(TimeSpan.FromSeconds(30)));
        _logger.HasNoLogContaining(LogLevel.Error, "Failed to get seeding downloads").ShouldBeTrue();
        await service.DidNotReceiveWithAnyArgs().DeleteDownload(default!, default);
        await service.DidNotReceiveWithAnyArgs().StopDownload(default!);
    }

    [Fact]
    public async Task ExecuteAsync_PendingLazyLibrarianClaimedHashesRead_CancelsAtOnceWithoutDeleting()
    {
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext);
        TestDataContextFactory.AddLazyLibrarianInstance(_fixture.DataContext);

        ITorrentItemWrapper torrent = CreateCancellableTorrent("pending-hash");
        IMockDownloadService service = _fixture.CreateMockDownloadService();
        service.ClientConfig.Returns(_fixture.DataContext.DownloadClients.First());
        service.GetSeedingDownloads(Arg.Any<bool>()).Returns([torrent]);
        service.FilterDownloadsToBeCleaned(Arg.Any<List<ITorrentItemWrapper>>(), Arg.Any<List<ISeedingRule>>())
            .Returns([]);
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(service);

        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<HttpResponseMessage> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeHttpMessageHandler handler = new();
        handler.SetupResponse((_, token) =>
        {
            started.SetResult();
            return pending.Task.WaitAsync(token);
        });
        IHttpClientFactory httpClientFactory = Substitute.For<IHttpClientFactory>();
        httpClientFactory.CreateClient(Arg.Any<string>()).Returns(new HttpClient(handler));
        LazyLibrarianService lazyLibrarianService = new(
            Substitute.For<ILogger<LazyLibrarianService>>(),
            httpClientFactory,
            _fixture.DryRunInterceptor);

        DownloadCleaner sut = CreateSut(lazyLibrarianService: lazyLibrarianService);
        using CancellationTokenSource cts = new();
        Task execute = sut.ExecuteAsync(cts.Token);
        _fixture.TimeProvider.Advance(TimeSpan.FromSeconds(10));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => execute.WaitAsync(TimeSpan.FromSeconds(30)));
        _logger.HasNoLogContaining(LogLevel.Error, "failed to process").ShouldBeTrue();
        await service.DidNotReceiveWithAnyArgs().DeleteDownload(default!, default);
        await service.DidNotReceiveWithAnyArgs().StopDownload(default!);
    }

    #endregion
}
