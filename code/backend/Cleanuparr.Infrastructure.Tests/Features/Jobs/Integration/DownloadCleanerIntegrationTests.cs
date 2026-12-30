using Cleanuparr.Infrastructure.Features.LazyLibrarian;
using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.Arr.Queue;
using Cleanuparr.Domain.Entities.Deluge.Response;
using Cleanuparr.Domain.Entities.HealthCheck;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Events.Interfaces;
using Cleanuparr.Infrastructure.Features.Arr.Interfaces;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.Amule;
using Cleanuparr.Infrastructure.Features.DownloadClient.Deluge;
using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using Cleanuparr.Infrastructure.Features.DownloadClient.Transmission;
using Cleanuparr.Infrastructure.Features.Files;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Infrastructure.Features.ItemStriker;
using Cleanuparr.Infrastructure.Features.Jobs;
using Cleanuparr.Infrastructure.Features.MalwareBlocker;
using Cleanuparr.Infrastructure.Http;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Infrastructure.Services;
using Cleanuparr.Infrastructure.Services.Interfaces;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Cleanuparr.Persistence.Models.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NSubstitute;
using QBittorrent.Client;
using Shouldly;
using TransmissionTorrentInfo = Transmission.API.RPC.Entity.TorrentInfo;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs.Integration;

[Collection(IntegrationTestCollection.Name)]
public class DownloadCleanerIntegrationTests : IDisposable
{
    private readonly IntegrationTestFixture _fixture;

    public DownloadCleanerIntegrationTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
    }

    public void Dispose()
    {
        Striker.RecurringHashes.Clear();
    }

    private DownloadCleaner CreateSut()
    {
        return new DownloadCleaner(
            Substitute.For<ILogger<DownloadCleaner>>(),
            _fixture.DataContext,
            _fixture.Cache,
            _fixture.RemovalQueue.Writer,
            _fixture.ArrClientFactory,
            _fixture.ArrQueueReader,
            _fixture.DownloadServiceFactory,
            _fixture.EventPublisher,
            _fixture.TimeProvider,
            _fixture.SeedingRulesService,
            _fixture.UnlinkedService,
            _fixture.DeadTorrentService,
            _fixture.OrphanedFilesService,
            _fixture.DryRunInterceptor,
            _fixture.ForceImportService,
            _fixture.LazyLibrarianService);
    }

    /// <summary>
    /// Creates a mock download service that uses the actual DB config (so seeding rules match by ID).
    /// </summary>
    private static IMockDownloadService CreateMockDownloadServiceWithDbConfig(DownloadClientConfig dbConfig)
    {
        var mock = Substitute.For<IMockDownloadService>();
        mock.ClientConfig.Returns(dbConfig);
        mock.LoginAsync().Returns(Task.CompletedTask);
        return mock;
    }

    [Fact]
    public async Task ArrManagedDownloads_AreExcludedFromCleanup()
    {
        // Arrange
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);
        var downloadClient = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext);

        string arrManagedHash = "arr_managed_hash_123";
        string orphanedHash = "orphaned_hash_456";

        var arrManagedDownload = CreateMockTorrentItem(arrManagedHash, "Managed.Show.S01E01");
        var orphanedDownload = CreateMockTorrentItem(orphanedHash, "Orphaned.Movie.2024");

        var mockDownloadService = CreateMockDownloadServiceWithDbConfig(downloadClient);
        mockDownloadService.GetSeedingDownloads(Arg.Any<bool>()).Returns([arrManagedDownload, orphanedDownload]);

        _fixture.DownloadServiceFactory.GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        // Setup arr queue reader to return the arr-managed hash
        var queueRecord = new QueueRecord
        {
            Id = 1,
            Title = "Managed.Show.S01E01",
            Protocol = "torrent",
            DownloadId = arrManagedHash
        };
        _fixture.SetupArrQueueReader(queueRecord);

        var sut = CreateSut();

        // Act - advance time past the 10s delay
        var executeTask = sut.ExecuteAsync();
        await _fixture.TimeProvider.AdvanceUntilCompleted(executeTask);

        // Assert: Only the orphaned download should be passed to filter/clean
        mockDownloadService.Received().FilterDownloadsToBeCleaned(
            Arg.Is<List<ITorrentItemWrapper>>(list =>
                list.Count == 1 && list[0].DownloadId == orphanedHash),
            Arg.Any<List<ISeedingRule>>());
    }

    [Fact]
    public async Task IgnoredDownloads_AreExcludedFromCleanup()
    {
        // Arrange
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);
        var downloadClient = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext);

        // Add a download name to the ignored list
        var generalConfig = await _fixture.DataContext.GeneralConfigs.FirstAsync();
        generalConfig.IgnoredDownloads.Add("ignored_download");
        await _fixture.DataContext.SaveChangesAsync();

        var ignoredDownload = CreateMockTorrentItem("some_hash", "ignored_download");
        var normalDownload = CreateMockTorrentItem("normal_hash", "Normal.Movie.2024");

        var mockDownloadService = CreateMockDownloadServiceWithDbConfig(downloadClient);
        mockDownloadService.GetSeedingDownloads(Arg.Any<bool>()).Returns([ignoredDownload, normalDownload]);

        _fixture.DownloadServiceFactory.GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        // No arr-managed downloads
        _fixture.ArrQueueReader.ReadAllAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>())
            .Returns([]);

        var sut = CreateSut();

        // Act
        var executeTask = sut.ExecuteAsync();
        await _fixture.TimeProvider.AdvanceUntilCompleted(executeTask);

        // Assert: Only the non-ignored download should be processed
        mockDownloadService.Received().FilterDownloadsToBeCleaned(
            Arg.Is<List<ITorrentItemWrapper>>(list =>
                list.Count == 1 && list[0].DownloadId == "normal_hash"),
            Arg.Any<List<ISeedingRule>>());
    }

    [Fact]
    public async Task NoDownloadClients_ExitsEarly()
    {
        // Arrange: No download clients configured (default seed has none)
        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: No download service interactions, no events
        _fixture.DownloadServiceFactory.DidNotReceive()
            .GetDownloadService(Arg.Any<DownloadClientConfig>());
        var events = await _fixture.EventsContext.Events.ToListAsync();
        events.ShouldBeEmpty();
    }

    [Fact]
    public async Task CleanedDownload_PublishesDownloadCleanedEvent()
    {
        // Arrange
        ITorrentItemWrapper torrent = CreateMockTorrentItem(
            "cleaned_hash_abc", "Completed.Movie.2024", category: "completed", ratio: 1.5, seedingHours: 24);
        RecordingDownloadService downloadService = SetupSeedingRuleRun(SeedingRuleAction.Delete, torrent);
        DownloadClientConfig downloadClient = downloadService.ClientConfig;

        var sut = CreateSut();

        // Act
        var executeTask = sut.ExecuteAsync();
        await _fixture.TimeProvider.AdvanceUntilCompleted(executeTask);

        // Assert: Full DownloadCleaned event property verification
        var events = await _fixture.EventsContext.Events.ToListAsync();
        events.Count.ShouldBe(1);

        var cleanedEvent = events.First(e => e.EventType == EventType.DownloadCleaned);
        cleanedEvent.Message.ShouldBe("Cleaned item from download client with reason: MaxRatioReached");
        cleanedEvent.Severity.ShouldBe(EventSeverity.Important);
        cleanedEvent.JobRunId.ShouldBe(_fixture.JobRunId);
        cleanedEvent.ArrInstanceId.ShouldBeNull();
        cleanedEvent.DownloadClientId.ShouldBe(downloadClient.Id);
        cleanedEvent.IsDryRun.ShouldBe(false);
        cleanedEvent.StrikeId.ShouldBeNull();
        cleanedEvent.TrackingId.ShouldBeNull();
        cleanedEvent.SearchStatus.ShouldBeNull();
        cleanedEvent.CompletedAt.ShouldBeNull();
        cleanedEvent.CycleId.ShouldBeNull();
        cleanedEvent.ItemTitle.ShouldBe("Completed.Movie.2024");
        cleanedEvent.ItemHash.ShouldBe("cleaned_hash_abc");
        cleanedEvent.CleanedCategory.ShouldBe("completed");
        cleanedEvent.SeedRatio.ShouldBe(1.5);
        cleanedEvent.SeedingTimeHours.ShouldBe(24.0);
        cleanedEvent.CleanReason.ShouldBe(CleanReason.MaxRatioReached);

        // Assert: Notification sent
        await _fixture.NotificationPublisher.Received(1)
            .NotifyDownloadCleaned(1.5, TimeSpan.FromHours(24), "completed", CleanReason.MaxRatioReached);
    }

    [Fact]
    public async Task UnlinkedDownload_PublishesCategoryChangedEvent()
    {
        // Arrange
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);
        var downloadClient = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddUnlinkedConfig(_fixture.DataContext,
            enabled: true, targetCategory: "unlinked", categories: ["completed"]);

        var torrent = CreateMockTorrentItem("unlinked_hash_xyz", "NoLinks.Movie.2024", category: "completed");

        var mockDownloadService = CreateMockDownloadServiceWithDbConfig(downloadClient);
        mockDownloadService.GetSeedingDownloads(Arg.Any<bool>()).Returns([torrent]);
        mockDownloadService.FilterDownloadsToChangeCategory(
            Arg.Any<List<ITorrentItemWrapper>>(), Arg.Any<UnlinkedConfig>())
            .Returns(ci => ci.Arg<List<ITorrentItemWrapper>>());
        mockDownloadService.GetHardLinkScanItemsAsync(Arg.Any<ITorrentItemWrapper>())
            .Returns(Task.FromResult<IEnumerable<(string FilePath, HardLinkScanAction Action)>?>([]));

        _fixture.DownloadServiceFactory.GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(mockDownloadService);

        // No arr-managed downloads
        _fixture.ArrQueueReader.ReadAllAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>())
            .Returns([]);

        var sut = CreateSut();

        // Act
        var executeTask = sut.ExecuteAsync();
        await _fixture.TimeProvider.AdvanceUntilCompleted(executeTask);

        // Assert: Full CategoryChanged event property verification
        var events = await _fixture.EventsContext.Events.ToListAsync();
        events.Count.ShouldBe(1);

        var categoryEvent = events.First(e => e.EventType == EventType.CategoryChanged);
        categoryEvent.Message.ShouldBe("Category changed from 'completed' to 'unlinked'");
        categoryEvent.Severity.ShouldBe(EventSeverity.Information);
        categoryEvent.JobRunId.ShouldBe(_fixture.JobRunId);
        categoryEvent.ArrInstanceId.ShouldBeNull();
        categoryEvent.DownloadClientId.ShouldBe(downloadClient.Id);
        categoryEvent.IsDryRun.ShouldBe(false);
        categoryEvent.StrikeId.ShouldBeNull();
        categoryEvent.TrackingId.ShouldBeNull();
        categoryEvent.SearchStatus.ShouldBeNull();
        categoryEvent.CompletedAt.ShouldBeNull();
        categoryEvent.CycleId.ShouldBeNull();
        categoryEvent.ItemTitle.ShouldBe("NoLinks.Movie.2024");
        categoryEvent.ItemHash.ShouldBe("unlinked_hash_xyz");
        categoryEvent.OldCategory.ShouldBe("completed");
        categoryEvent.NewCategory.ShouldBe("unlinked");
        categoryEvent.IsCategoryTag.ShouldBe(false);

        // Assert: Notification sent
        await _fixture.NotificationPublisher.Received(1)
            .NotifyCategoryChanged("completed", "unlinked", false);
    }

    [Fact]
    public async Task StopRule_StopsTheDownloadAndPublishesDownloadStoppedEvent()
    {
        // Arrange
        RecordingDownloadService downloadService = SetupSeedingRuleRun(
            SeedingRuleAction.Stop,
            CreateMockTorrentItem("stop_hash", "Seeding.Movie.2024", category: "completed", ratio: 2.0, seedingHours: 10));

        DownloadCleaner sut = CreateSut();

        // Act
        Task executeTask = sut.ExecuteAsync();
        await _fixture.TimeProvider.AdvanceUntilCompleted(executeTask);

        // Assert: the torrent was stopped and stayed in the client
        downloadService.StoppedHashes.ShouldBe(["stop_hash"]);
        downloadService.DeletedHashes.ShouldBeEmpty();

        List<AppEvent> events = await _fixture.EventsContext.Events.ToListAsync();
        AppEvent stoppedEvent = events.ShouldHaveSingleItem();
        stoppedEvent.EventType.ShouldBe(EventType.DownloadStopped);
        stoppedEvent.Severity.ShouldBe(EventSeverity.Important);
        stoppedEvent.ItemTitle.ShouldBe("Seeding.Movie.2024");
        stoppedEvent.ItemHash.ShouldBe("stop_hash");
        stoppedEvent.CleanedCategory.ShouldBe("completed");
        stoppedEvent.SeedRatio.ShouldBe(2.0);
        stoppedEvent.SeedingTimeHours.ShouldBe(10.0);
        stoppedEvent.CleanReason.ShouldBe(CleanReason.MaxRatioReached);

        await _fixture.NotificationPublisher.Received(1)
            .NotifyDownloadStopped(2.0, TimeSpan.FromHours(10), "completed", CleanReason.MaxRatioReached);
    }

    [Fact]
    public async Task StopRule_SecondRunOverTheStoppedDownload_DoesNothing()
    {
        // Arrange
        ITorrentItemWrapper torrent = CreateMockTorrentItem(
            "stop_hash", "Seeding.Movie.2024", category: "completed", ratio: 2.0, seedingHours: 10);
        RecordingDownloadService downloadService = SetupSeedingRuleRun(SeedingRuleAction.Stop, torrent);

        Task firstRun = CreateSut().ExecuteAsync();
        await _fixture.TimeProvider.AdvanceUntilCompleted(firstRun);

        // The clients keep listing a stopped torrent as seeding.
        torrent.IsStopped.Returns(true);

        // Act
        Task secondRun = CreateSut().ExecuteAsync();
        await _fixture.TimeProvider.AdvanceUntilCompleted(secondRun);

        // Assert: no second stop and no second event
        downloadService.StoppedHashes.ShouldBe(["stop_hash"]);

        List<AppEvent> events = await _fixture.EventsContext.Events.ToListAsync();
        events.ShouldHaveSingleItem();

        await _fixture.NotificationPublisher.Received(1)
            .NotifyDownloadStopped(Arg.Any<double>(), Arg.Any<TimeSpan>(), Arg.Any<string>(), Arg.Any<CleanReason>());
    }

    [Fact]
    public async Task DeleteRule_StillDeletesADownloadThatIsAlreadyStopped()
    {
        // Arrange: Deluge and Transmission list paused but finished torrents as seeding
        RecordingDownloadService downloadService = SetupSeedingRuleRun(
            SeedingRuleAction.Delete,
            CreateMockTorrentItem(
                "paused_hash", "Paused.Movie.2024", category: "completed", ratio: 2.0, seedingHours: 10, isStopped: true));

        DownloadCleaner sut = CreateSut();

        // Act
        Task executeTask = sut.ExecuteAsync();
        await _fixture.TimeProvider.AdvanceUntilCompleted(executeTask);

        // Assert
        downloadService.DeletedHashes.ShouldBe(["paused_hash"]);
        downloadService.StoppedHashes.ShouldBeEmpty();

        List<AppEvent> events = await _fixture.EventsContext.Events.ToListAsync();
        events.ShouldHaveSingleItem().EventType.ShouldBe(EventType.DownloadCleaned);
    }

    [Fact]
    public async Task UnknownRuleAction_LeavesTheDownloadAlone()
    {
        // Arrange
        RecordingDownloadService downloadService = SetupSeedingRuleRun(
            SeedingRuleAction.Delete,
            CreateMockTorrentItem("future_hash", "Future.Movie.2024", category: "completed", ratio: 2.0, seedingHours: 10));

        // Only a newer version can write an action this build does not know.
        await _fixture.DataContext.Database.ExecuteSqlRawAsync(
            """UPDATE "QBitSeedingRules" SET "Action" = 'fromthefuture'""");

        DownloadCleaner sut = CreateSut();

        // Act
        Task executeTask = sut.ExecuteAsync();
        await _fixture.TimeProvider.AdvanceUntilCompleted(executeTask);

        // Assert
        downloadService.DeletedHashes.ShouldBeEmpty();
        downloadService.StoppedHashes.ShouldBeEmpty();

        List<AppEvent> events = await _fixture.EventsContext.Events.ToListAsync();
        events.ShouldBeEmpty();
    }

    [Fact]
    public async Task ClientReplyWithImpossibleDate_CleanupStillRemovesTheNormalTorrent()
    {
        // Arrange
        DownloadClientConfig downloadClient = TestDataContextFactory.AddDownloadClient(
            _fixture.DataContext,
            name: "Test aMule",
            typeName: DownloadClientTypeName.Amule);
        _fixture.DataContext.AmuleSeedingRules.Add(new AmuleSeedingRule
        {
            Id = Guid.NewGuid(),
            DownloadClientConfigId = downloadClient.Id,
            Name = "incoming rule",
            Categories = ["incoming"],
            TrackerPatterns = [],
            PrivacyType = TorrentPrivacyType.Both,
            MaxRatio = -1,
            MinSeedTime = 0,
            MaxSeedTime = 1,
            DeleteSourceFiles = true,
            Action = SeedingRuleAction.Delete,
        });
        await _fixture.DataContext.SaveChangesAsync();

        const string badHash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string normalHash = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        RecordingDownloadService downloadService = new(downloadClient, () =>
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            long milliseconds = now.ToUnixTimeSeconds() * 1000;
            List<ITorrentItemWrapper> torrents =
            [
                new AmuleItemWrapper(
                    AmuleTestData.SharedDetail(hash: badHash, sharedSince: milliseconds, lastUpload: milliseconds),
                    "incoming",
                    now),
                new AmuleItemWrapper(
                    AmuleTestData.SharedDetail(
                        hash: normalHash,
                        sharedSince: now.ToUnixTimeSeconds() - 7200,
                        lastUpload: null),
                    "incoming",
                    now),
            ];
            return torrents;
        });

        _fixture.DryRunInterceptor
            .InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .ReturnsForAnyArgs(ci => ci.ArgAt<Func<Task>>(0).Invoke());
        _fixture.DownloadServiceFactory.GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(downloadService);
        _fixture.SetupArrQueueReader();

        DownloadCleaner sut = CreateSut();

        // Act
        Task executeTask = sut.ExecuteAsync();
        await _fixture.TimeProvider.AdvanceUntilCompleted(executeTask);

        // Assert
        downloadService.DeletedHashes.ShouldBe([normalHash]);
    }

    public static TheoryData<DownloadClientTypeName, double> NonFiniteClientRatios => new()
    {
        { DownloadClientTypeName.qBittorrent, double.NaN },
        { DownloadClientTypeName.qBittorrent, double.PositiveInfinity },
        { DownloadClientTypeName.Deluge, double.NaN },
        { DownloadClientTypeName.Deluge, double.PositiveInfinity },
        { DownloadClientTypeName.Transmission, double.NaN },
        { DownloadClientTypeName.Transmission, double.PositiveInfinity },
    };

    [Theory]
    [MemberData(nameof(NonFiniteClientRatios))]
    public async Task NonFiniteRatio_WhenMaxRatioIsZero_KeepsTorrent(DownloadClientTypeName typeName, double ratio)
    {
        const string hash = "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee";
        ITorrentItemWrapper torrent = CreateClientWrapper(typeName, hash, ratio);
        RecordingDownloadService downloadService = SetupSeedingRuleRun(typeName, SeedingRuleAction.Delete, 0, 0, -1, torrent);

        DownloadCleaner sut = CreateSut();

        Task executeTask = sut.ExecuteAsync();
        await _fixture.TimeProvider.AdvanceUntilCompleted(executeTask);

        downloadService.DeletedHashes.ShouldBeEmpty();
        (await _fixture.EventsContext.Events.ToListAsync()).ShouldBeEmpty();
    }

    [Theory]
    [MemberData(nameof(NonFiniteClientRatios))]
    public async Task NonFiniteRatio_WhenMaxSeedTimeIsReached_RemovesTorrentAndRecordsZeroRatio(
        DownloadClientTypeName typeName,
        double ratio)
    {
        const string hash = "ffffffffffffffffffffffffffffffff";
        ITorrentItemWrapper torrent = CreateClientWrapper(typeName, hash, ratio);
        RecordingDownloadService downloadService = SetupSeedingRuleRun(typeName, SeedingRuleAction.Delete, -1, 0, 1, torrent);

        DownloadCleaner sut = CreateSut();

        Task executeTask = sut.ExecuteAsync();
        await _fixture.TimeProvider.AdvanceUntilCompleted(executeTask);

        downloadService.DeletedHashes.ShouldBe([hash]);
        AppEvent cleanedEvent = (await _fixture.EventsContext.Events.ToListAsync()).ShouldHaveSingleItem();
        cleanedEvent.EventType.ShouldBe(EventType.DownloadCleaned);
        cleanedEvent.CleanReason.ShouldBe(CleanReason.MaxSeedTimeReached);
        cleanedEvent.SeedRatio.ShouldBe(0.0);
    }

    private static ITorrentItemWrapper CreateClientWrapper(DownloadClientTypeName typeName, string hash, double ratio)
    {
        const string category = "completed";
        const long seedingTimeSeconds = 10 * 3600;
        return typeName switch
        {
            DownloadClientTypeName.qBittorrent => new QBitItemWrapper(
                new TorrentInfo
                {
                    Hash = hash,
                    Name = "Non-finite ratio",
                    Category = category,
                    Ratio = ratio,
                    SeedingTime = TimeSpan.FromSeconds(seedingTimeSeconds),
                },
                new List<TorrentTracker>(),
                isPrivate: false),
            DownloadClientTypeName.Deluge => new DelugeItemWrapper(new DownloadStatus
            {
                Hash = hash,
                Name = "Non-finite ratio",
                State = DelugeState.Seeding,
                Label = category,
                Ratio = (float)ratio,
                SeedingTime = seedingTimeSeconds,
                Trackers = new List<Tracker>(),
                DownloadLocation = $"/downloads/{category}",
            }),
            DownloadClientTypeName.Transmission => new TransmissionItemWrapper(new TransmissionTorrentInfo
            {
                HashString = hash,
                Name = "Non-finite ratio",
                DownloadDir = $"/downloads/{category}",
                uploadRatio = ratio,
                SecondsSeeding = seedingTimeSeconds,
                Status = 6,
            }),
            _ => throw new ArgumentOutOfRangeException(nameof(typeName)),
        };
    }

    private void AddSeedingRule(
        DownloadClientConfig downloadClient,
        DownloadClientTypeName typeName,
        SeedingRuleAction action,
        double maxRatio,
        double minSeedTime,
        double maxSeedTime)
    {
        ISeedingRule rule = typeName switch
        {
            DownloadClientTypeName.qBittorrent => new QBitSeedingRule(),
            DownloadClientTypeName.Deluge => new DelugeSeedingRule(),
            DownloadClientTypeName.Transmission => new TransmissionSeedingRule(),
            DownloadClientTypeName.uTorrent => new UTorrentSeedingRule(),
            DownloadClientTypeName.rTorrent => new RTorrentSeedingRule(),
            DownloadClientTypeName.Amule => new AmuleSeedingRule(),
            _ => throw new ArgumentOutOfRangeException(nameof(typeName)),
        };
        rule.Name = "Test rule";
        rule.Categories = ["completed"];
        rule.PrivacyType = TorrentPrivacyType.Both;
        rule.MaxRatio = maxRatio;
        rule.MinSeedTime = minSeedTime;
        rule.MaxSeedTime = maxSeedTime;
        rule.Action = action;
        rule.DownloadClientConfigId = downloadClient.Id;
        _fixture.DataContext.Add(rule);
        _fixture.DataContext.SaveChanges();
    }

    [Fact]
    public async Task ClientReplyWithNaNRatio_CleanupKeepsItAndRemovesTheNormalTorrent()
    {
        // Arrange
        const string badHash = "cccccccccccccccccccccccccccccccc";
        const string normalHash = "dddddddddddddddddddddddddddddddd";
        ITorrentItemWrapper bad = new QBitItemWrapper(
            new TorrentInfo
            {
                Hash = badHash,
                Name = "Bad ratio",
                Category = "completed",
                Ratio = double.NaN,
                SeedingTime = TimeSpan.FromHours(10),
            },
            new List<TorrentTracker>(),
            isPrivate: false);
        ITorrentItemWrapper normal = new QBitItemWrapper(
            new TorrentInfo
            {
                Hash = normalHash,
                Name = "Normal ratio",
                Category = "completed",
                Ratio = 2.0,
                SeedingTime = TimeSpan.FromHours(10),
            },
            new List<TorrentTracker>(),
            isPrivate: false);
        RecordingDownloadService downloadService = SetupSeedingRuleRun(SeedingRuleAction.Delete, bad, normal);

        DownloadCleaner sut = CreateSut();

        // Act
        Task executeTask = sut.ExecuteAsync();
        await _fixture.TimeProvider.AdvanceUntilCompleted(executeTask);

        // Assert
        downloadService.DeletedHashes.ShouldBe([normalHash]);
    }

    /// <summary>
    /// Seeds a client with one seeding rule and a recording client over the given torrents.
    /// The cleanup loop itself runs, rather than a mocked service.
    /// </summary>
    private RecordingDownloadService SetupSeedingRuleRun(SeedingRuleAction action, params ITorrentItemWrapper[] torrents) =>
        SetupSeedingRuleRun(DownloadClientTypeName.qBittorrent, action, 1.0, 1.0, -1, torrents);

    private RecordingDownloadService SetupSeedingRuleRun(
        DownloadClientTypeName typeName,
        SeedingRuleAction action,
        double maxRatio,
        double minSeedTime,
        double maxSeedTime,
        params ITorrentItemWrapper[] torrents)
    {
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);
        DownloadClientConfig downloadClient = TestDataContextFactory.AddDownloadClient(_fixture.DataContext, typeName: typeName);
        AddSeedingRule(downloadClient, typeName, action, maxRatio, minSeedTime, maxSeedTime);

        RecordingDownloadService downloadService = new(downloadClient, torrents.ToList());

        _fixture.DryRunInterceptor
            .InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .ReturnsForAnyArgs(ci => ci.ArgAt<Func<Task>>(0).Invoke());

        _fixture.DownloadServiceFactory.GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(downloadService);

        // No arr-managed downloads
        _fixture.SetupArrQueueReader();

        return downloadService;
    }

    /// <summary>
    /// Records the delete and stop calls the cleanup loop makes instead of sending them to a client.
    /// </summary>
    private sealed class RecordingDownloadService : ISeedingCleanupCapable
    {
        private readonly Func<Task<List<ITorrentItemWrapper>>> _seedingDownloads;

        public RecordingDownloadService(DownloadClientConfig clientConfig, List<ITorrentItemWrapper> seedingDownloads)
            : this(clientConfig, () => Task.FromResult(seedingDownloads))
        {
        }

        public RecordingDownloadService(DownloadClientConfig clientConfig, Func<List<ITorrentItemWrapper>> seedingDownloads)
            : this(clientConfig, () => Task.FromResult(seedingDownloads()))
        {
        }

        private RecordingDownloadService(DownloadClientConfig clientConfig, Func<Task<List<ITorrentItemWrapper>>> seedingDownloads)
        {
            ClientConfig = clientConfig;
            _seedingDownloads = seedingDownloads;
        }

        public DownloadClientConfig ClientConfig { get; }

        public List<string> DeletedHashes { get; } = [];

        public List<string> StoppedHashes { get; } = [];

        public Task LoginAsync() => Task.CompletedTask;

        public Task<HealthCheckResult> HealthCheckAsync() => throw new NotSupportedException();

        public Task DeleteDownload(IDownloadItem item, bool deleteSourceFiles)
        {
            DeletedHashes.Add(item.DownloadId);

            return Task.CompletedTask;
        }

        public Task StopDownload(IDownloadItem item)
        {
            StoppedHashes.Add(item.DownloadId);

            return Task.CompletedTask;
        }

        public Task<List<ITorrentItemWrapper>> GetSeedingDownloads(bool includeTrackers) => _seedingDownloads();

        public void Dispose()
        {
        }
    }

    private static ITorrentItemWrapper CreateMockTorrentItem(
        string hash,
        string name,
        string? category = null,
        double ratio = 0,
        double seedingHours = 0,
        bool isStopped = false)
    {
        var mock = Substitute.For<ITorrentItemWrapper>();
        mock.DownloadId.Returns(hash);
        mock.IsHeldBy(Arg.Any<IReadOnlySet<string>>()).Returns(call => call.Arg<IReadOnlySet<string>>().Contains(hash));
        mock.Name.Returns(name);
        mock.Category.Returns(category);
        mock.Ratio.Returns(ratio);
        mock.SeedingTimeSeconds.Returns((long)TimeSpan.FromHours(seedingHours).TotalSeconds);
        mock.IsStopped.Returns(isStopped);
        mock.IsIgnored(Arg.Any<List<string>>()).Returns(ci =>
        {
            var ignoredList = ci.Arg<List<string>>();
            return ignoredList.Contains(name, StringComparer.InvariantCultureIgnoreCase);
        });
        return mock;
    }
}
