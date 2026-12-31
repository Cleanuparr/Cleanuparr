using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.Arr.Queue;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Arr.ForceImport;
using Cleanuparr.Infrastructure.Features.Arr.Interfaces;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.Jobs;
using Cleanuparr.Infrastructure.Features.MalwareBlocker;
using Cleanuparr.Infrastructure.Services.Interfaces;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Cleanuparr.Persistence.Models.Configuration.General;
using Cleanuparr.Persistence.Models.Configuration.MalwareBlocker;
using Cleanuparr.Persistence.Models.Configuration.QueueCleaner;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;
using Xunit;
using MalwareBlockerJob = Cleanuparr.Infrastructure.Features.Jobs.MalwareBlocker;
using QueueCleanerJob = Cleanuparr.Infrastructure.Features.Jobs.QueueCleaner;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs;

[Collection(JobHandlerCollection.Name)]
public sealed class IgnoredDownloadsListGrowthTests : IDisposable
{
    private readonly JobHandlerFixture _fixture;

    public IgnoredDownloadsListGrowthTests(JobHandlerFixture fixture)
    {
        _fixture = fixture;
        _fixture.RecreateDataContext();
        _fixture.ResetMocks();
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task QueueCleaner_WithSeveralArrInstances_KeepsSettingsListUnchangedAndIgnoresBothLists()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext, "http://sonarr-one:8989");
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext, "http://sonarr-two:8989");

        GeneralConfig generalConfig = _fixture.DataContext.GeneralConfigs.First();
        generalConfig.IgnoredDownloads = ["general-ignore"];
        QueueCleanerConfig queueCleanerConfig = _fixture.DataContext.QueueCleanerConfigs.First();
        queueCleanerConfig.IgnoredDownloads = ["queue-ignore"];
        _fixture.DataContext.SaveChanges();

        IMockDownloadService downloadService = _fixture.CreateMockDownloadService();
        downloadService.ClientConfig.Returns(client);
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(downloadService);

        IArrClient arrClient = Substitute.For<IArrClient>();
        arrClient.IsRecordValid(Arg.Any<QueueRecord>()).Returns(true);
        arrClient.HasContentId(Arg.Any<QueueRecord>()).Returns(true);
        _fixture.ArrClientFactory.GetClient(InstanceType.Sonarr, Arg.Any<float>()).Returns(arrClient);
        _fixture.ArrQueueReader
            .ReadAllAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>())
            .Returns([CreateQueueRecord("general-ignore"), CreateQueueRecord("queue-ignore"), CreateQueueRecord("regular-id")]);

        List<string> observedDownloadIds = [];
        List<List<string>> observedIgnoredLists = [];
        List<List<string>> observedSettingsLists = [];
        IQueueCheckService queueCheckService = Substitute.For<IQueueCheckService>();
        queueCheckService
            .CheckAsync(Arg.Any<IQueueCheckCapable>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(call =>
            {
                observedDownloadIds.Add(call.ArgAt<string>(1));
                observedIgnoredLists.Add(call.ArgAt<IReadOnlyList<string>>(2).ToList());
                observedSettingsLists.Add(ContextProvider.Get<GeneralConfig>(nameof(GeneralConfig)).IgnoredDownloads.ToList());
                return Task.FromResult(new DownloadCheckResult());
            });
        _fixture.ForceImportService
            .TryImportAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>(), Arg.Any<QueueRecord>())
            .Returns(ForceImportOutcome.NotApplicable);
        _fixture.ForceImportService
            .ReconcileAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>(), Arg.Any<IReadOnlySet<string>>())
            .Returns(Task.CompletedTask);

        IConnectivityChecker connectivityChecker = Substitute.For<IConnectivityChecker>();
        connectivityChecker.IsOnlineAsync(Arg.Any<GeneralConfig>(), Arg.Any<CancellationToken>()).Returns(true);

        QueueCleanerJob sut = new(
            _fixture.CreateLogger<QueueCleanerJob>(),
            _fixture.DataContext,
            _fixture.Cache,
            _fixture.RemovalQueue.Writer,
            _fixture.ArrClientFactory,
            _fixture.ArrQueueReader,
            _fixture.DownloadServiceFactory,
            _fixture.EventPublisher,
            _fixture.DryRunInterceptor,
            connectivityChecker,
            _fixture.ForceImportService,
            queueCheckService,
            _fixture.LazyLibrarianServiceQC);

        await sut.ExecuteAsync();

        observedDownloadIds.ShouldBe(["regular-id", "regular-id"]);
        observedSettingsLists.Count.ShouldBe(2);
        foreach (List<string> observed in observedSettingsLists)
        {
            observed.ShouldBe(["general-ignore"]);
        }

        observedIgnoredLists.Count.ShouldBe(2);
        foreach (List<string> observed in observedIgnoredLists)
        {
            observed.ShouldBe(["general-ignore", "queue-ignore"]);
        }

        _fixture.RemovalQueue.Reader.Count.ShouldBe(0);
    }

    [Fact]
    public async Task MalwareBlocker_WithSeveralArrInstances_KeepsSettingsListUnchangedAndIgnoresBothLists()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        EnableSonarrBlocklist();
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext, "http://sonarr-one:8989");
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext, "http://sonarr-two:8989");

        GeneralConfig generalConfig = _fixture.DataContext.GeneralConfigs.First();
        generalConfig.IgnoredDownloads = ["general-ignore"];
        ContentBlockerConfig contentBlockerConfig = _fixture.DataContext.ContentBlockerConfigs.First();
        contentBlockerConfig.IgnoredDownloads = ["blocker-ignore"];
        _fixture.DataContext.SaveChanges();

        IMockDownloadService downloadService = _fixture.CreateMockDownloadService();
        downloadService.ClientConfig.Returns(client);
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(downloadService);

        IArrClient arrClient = Substitute.For<IArrClient>();
        arrClient.IsRecordValid(Arg.Any<QueueRecord>()).Returns(true);
        arrClient.HasContentId(Arg.Any<QueueRecord>()).Returns(true);
        _fixture.ArrClientFactory.GetClient(InstanceType.Sonarr, Arg.Any<float>()).Returns(arrClient);
        _fixture.ArrQueueReader
            .ReadAllAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>())
            .Returns([CreateQueueRecord("general-ignore"), CreateQueueRecord("blocker-ignore"), CreateQueueRecord("regular-id")]);

        List<string> observedDownloadIds = [];
        List<List<string>> observedIgnoredLists = [];
        List<List<string>> observedSettingsLists = [];
        IFileBlockingService fileBlockingService = Substitute.For<IFileBlockingService>();
        fileBlockingService
            .BlockUnwantedFilesAsync(Arg.Any<IFileBlockingCapable>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(call =>
            {
                observedDownloadIds.Add(call.ArgAt<string>(1));
                observedIgnoredLists.Add(call.ArgAt<IReadOnlyList<string>>(2).ToList());
                observedSettingsLists.Add(ContextProvider.Get<GeneralConfig>(nameof(GeneralConfig)).IgnoredDownloads.ToList());
                return Task.FromResult(new BlockFilesResult());
            });

        MalwareBlockerJob sut = new(
            _fixture.CreateLogger<MalwareBlockerJob>(),
            _fixture.DataContext,
            _fixture.Cache,
            _fixture.RemovalQueue.Writer,
            _fixture.ArrClientFactory,
            _fixture.ArrQueueReader,
            _fixture.DownloadServiceFactory,
            _fixture.BlocklistProvider,
            fileBlockingService,
            _fixture.EventPublisher,
            _fixture.DryRunInterceptor,
            _fixture.ForceImportService,
            _fixture.LazyLibrarianServiceCB);

        await sut.ExecuteAsync();

        observedDownloadIds.ShouldBe(["regular-id", "regular-id"]);
        observedSettingsLists.Count.ShouldBe(2);
        foreach (List<string> observed in observedSettingsLists)
        {
            observed.ShouldBe(["general-ignore"]);
        }

        observedIgnoredLists.Count.ShouldBe(2);
        foreach (List<string> observed in observedIgnoredLists)
        {
            observed.ShouldBe(["general-ignore", "blocker-ignore"]);
        }

        _fixture.RemovalQueue.Reader.Count.ShouldBe(0);
    }

    [Fact]
    public async Task DownloadCleaner_WithSeveralArrInstances_KeepsSettingsListUnchangedAndIgnoresBothLists()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext);
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext, "http://sonarr-one:8989");
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext, "http://sonarr-two:8989");

        GeneralConfig generalConfig = _fixture.DataContext.GeneralConfigs.First();
        generalConfig.IgnoredDownloads = ["general-ignore"];
        DownloadCleanerConfig downloadCleanerConfig = _fixture.DataContext.DownloadCleanerConfigs.First();
        downloadCleanerConfig.IgnoredDownloads = ["cleaner-ignore"];
        _fixture.DataContext.SaveChanges();

        List<List<string>> observedIgnoredLists = [];
        List<List<string>> observedSettingsLists = [];

        ITorrentItemWrapper generalIgnored = CreateTorrent("general-ignore", observedIgnoredLists, observedSettingsLists);
        ITorrentItemWrapper cleanerIgnored = CreateTorrent("cleaner-ignore", observedIgnoredLists, observedSettingsLists);
        ITorrentItemWrapper regular = CreateTorrent("regular-id", observedIgnoredLists, observedSettingsLists);

        IMockDownloadService downloadService = _fixture.CreateMockDownloadService();
        downloadService.ClientConfig.Returns(client);
        downloadService.GetSeedingDownloads(Arg.Any<bool>()).Returns([generalIgnored, cleanerIgnored, regular]);
        List<List<string>> cleanedLists = [];
        downloadService
            .FilterDownloadsToBeCleaned(Arg.Any<List<ITorrentItemWrapper>>(), Arg.Any<List<ISeedingRule>>())
            .Returns(call =>
            {
                cleanedLists.Add(call.ArgAt<List<ITorrentItemWrapper>>(0).Select(x => x.DownloadId).ToList());
                return [];
            });
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(downloadService);

        IArrClient arrClient = Substitute.For<IArrClient>();
        _fixture.ArrClientFactory.GetClient(InstanceType.Sonarr, Arg.Any<float>()).Returns(arrClient);
        _fixture.ArrQueueReader
            .ReadAllAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>())
            .Returns([]);

        DownloadCleaner sut = new(
            _fixture.CreateLogger<DownloadCleaner>(),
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

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        observedSettingsLists.Count.ShouldBe(3);
        foreach (List<string> observed in observedSettingsLists)
        {
            observed.ShouldBe(["general-ignore"]);
        }

        observedIgnoredLists.Count.ShouldBe(3);
        foreach (List<string> observed in observedIgnoredLists)
        {
            observed.ShouldBe(["general-ignore", "cleaner-ignore"]);
        }

        cleanedLists.Count.ShouldBe(1);
        cleanedLists[0].ShouldBe(["regular-id"]);
    }

    private static QueueRecord CreateQueueRecord(string downloadId) => new()
    {
        Id = 1,
        DownloadId = downloadId,
        Title = $"Download {downloadId}",
        Protocol = "torrent",
        SeriesId = 1,
        EpisodeId = 1
    };

    private static ITorrentItemWrapper CreateTorrent(
        string hash,
        List<List<string>> observedIgnoredLists,
        List<List<string>> observedSettingsLists)
    {
        ITorrentItemWrapper torrent = Substitute.For<ITorrentItemWrapper>();
        torrent.DownloadId.Returns(hash);
        torrent.Name.Returns($"Torrent {hash}");
        torrent.IsHeldBy(Arg.Any<IReadOnlySet<string>>()).Returns(false);
        torrent.IsIgnored(Arg.Any<IReadOnlyList<string>>()).Returns(call =>
        {
            IReadOnlyList<string> ignoredDownloads = call.ArgAt<IReadOnlyList<string>>(0);
            observedIgnoredLists.Add(ignoredDownloads.ToList());
            observedSettingsLists.Add(ContextProvider.Get<GeneralConfig>(nameof(GeneralConfig)).IgnoredDownloads.ToList());
            return ignoredDownloads.Contains(hash, StringComparer.InvariantCultureIgnoreCase);
        });
        return torrent;
    }

    private void EnableSonarrBlocklist()
    {
        ContentBlockerConfig config = _fixture.DataContext.ContentBlockerConfigs.First();
        config.Sonarr = new BlocklistSettings { Enabled = true };
        _fixture.DataContext.SaveChanges();
    }
}
