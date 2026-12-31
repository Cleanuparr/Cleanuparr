using Cleanuparr.Domain.Entities.Arr.Queue;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Arr;
using Cleanuparr.Infrastructure.Features.Arr.ForceImport;
using Cleanuparr.Infrastructure.Features.Arr.Interfaces;
using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using Cleanuparr.Infrastructure.Features.DownloadRemover.Models;
using Cleanuparr.Infrastructure.Services.Interfaces;
using Cleanuparr.Infrastructure.Tests.Features.DownloadClient;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Cleanuparr.Persistence.Models.Configuration.General;
using Cleanuparr.Persistence.Models.Configuration.QueueCleaner;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Newtonsoft.Json.Linq;
using QBittorrent.Client;
using Shouldly;
using Xunit;
using QueueCleanerJob = Cleanuparr.Infrastructure.Features.Jobs.QueueCleaner;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs;

[Collection(JobHandlerCollection.Name)]
public class QueueCleanerIgnoredCategoryTests : IDisposable
{
    private readonly JobHandlerFixture _fixture;
    private readonly ILogger<QueueCleanerJob> _logger;
    private readonly IConnectivityChecker _connectivityChecker;
    private IArrClient _arrClient = null!;
    private QBitServiceFixture _qbitFixture = null!;

    public QueueCleanerIgnoredCategoryTests(JobHandlerFixture fixture)
    {
        _fixture = fixture;
        _fixture.RecreateDataContext();
        _fixture.ResetMocks();
        _logger = _fixture.CreateLogger<QueueCleanerJob>();
        _connectivityChecker = Substitute.For<IConnectivityChecker>();
        _connectivityChecker.IsOnlineAsync(Arg.Any<GeneralConfig>(), Arg.Any<CancellationToken>()).Returns(true);
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }

    private QueueCleanerJob CreateSut()
    {
        return new QueueCleanerJob(
            _logger,
            _fixture.DataContext,
            _fixture.Cache,
            _fixture.RemovalQueue.Writer,
            _fixture.ArrClientFactory,
            _fixture.ArrQueueReader,
            _fixture.DownloadServiceFactory,
            _fixture.EventPublisher,
            _fixture.DryRunInterceptor,
            _connectivityChecker,
            _fixture.ForceImportService,
            _fixture.QueueCheckService,
            _fixture.LazyLibrarianServiceQC
        );
    }

    private void Arrange(string category, string ignoredPattern, bool isPrivate = false, bool forceImport = true)
    {
        GeneralConfig generalConfig = _fixture.DataContext.GeneralConfigs.First();
        generalConfig.IgnoredDownloads = [ignoredPattern];
        _fixture.DataContext.SaveChanges();

        QueueCleanerConfig queueCleanerConfig = _fixture.DataContext.QueueCleanerConfigs.First();
        queueCleanerConfig.FailedImport = queueCleanerConfig.FailedImport with
        {
            ForceImport = forceImport,
            MaxStrikes = 3,
        };
        _fixture.DataContext.SaveChanges();

        ArrConfig sonarrConfig = _fixture.DataContext.ArrConfigs.First(x => x.Type == InstanceType.Sonarr);
        sonarrConfig.FailedImportMaxStrikes = 3;
        _fixture.DataContext.SaveChanges();

        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);

        _arrClient = Substitute.For<IArrClient>();
        _arrClient.IsRecordValid(Arg.Any<QueueRecord>()).Returns(true);
        _arrClient.HasContentId(Arg.Any<QueueRecord>()).Returns(true);
        _arrClient.ShouldRemoveFromQueue(
            Arg.Any<InstanceType>(),
            Arg.Any<QueueRecord>(),
            Arg.Any<bool>(),
            Arg.Any<short>()
        ).Returns(true);
        _fixture.ArrClientFactory.GetClient(InstanceType.Sonarr, Arg.Any<float>()).Returns(_arrClient);

        QueueRecord queueRecord = new()
        {
            Id = 1,
            DownloadId = "ABC123DEF456",
            DownloadClient = "Test qBittorrent",
            Title = "Failed Import",
            Protocol = "torrent",
            SeriesId = 1,
            EpisodeId = 1,
            TrackedDownloadStatus = "warning",
            TrackedDownloadState = "importFailed",
        };
        _fixture.ArrQueueReader.ReadAllAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>()).Returns([queueRecord]);

        _qbitFixture = new QBitServiceFixture();
        _qbitFixture.ClientWrapper.LoginAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(Task.CompletedTask);
        _qbitFixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains("ABC123DEF456")))
            .Returns(
            [
                new TorrentInfo
                {
                    Hash = "ABC123DEF456",
                    Name = "Failed Import",
                    Category = category,
                    State = TorrentState.StalledDownload,
                    AdditionalData = new Dictionary<string, JToken> { ["private"] = JToken.FromObject(isPrivate) },
                }
            ]);
        _qbitFixture.ClientWrapper.GetTorrentTrackersAsync("ABC123DEF456").Returns(Array.Empty<TorrentTracker>());

        QBitService qbitService = _qbitFixture.CreateSut();
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(qbitService);

        _fixture.ForceImportService
            .TryImportAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>(), Arg.Any<QueueRecord>())
            .Returns(ForceImportOutcome.NotApplicable);
    }

    [Fact]
    public async Task ProcessInstance_IgnoredCategoryWithForceImportOn_SkipsForceImportAndFailedImportCheck()
    {
        Arrange(category: "ignored-category", ignoredPattern: "ignored-category");
        QueueCleanerJob sut = CreateSut();

        await sut.ExecuteAsync();

        await _fixture.ForceImportService.DidNotReceive()
            .TryImportAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>(), Arg.Any<QueueRecord>());
        await _arrClient.DidNotReceive()
            .ShouldRemoveFromQueue(Arg.Any<InstanceType>(), Arg.Any<QueueRecord>(), Arg.Any<bool>(), Arg.Any<short>());
        _fixture.RemovalQueue.Reader.Count.ShouldBe(0);
        _qbitFixture.Logger.HasLogContaining(LogLevel.Information, "download is ignored").ShouldBeTrue();
        _logger.HasNoLogContaining(LogLevel.Information, "download is ignored").ShouldBeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessInstance_IgnoredCategoryAtFailedImportStrikeLimit_IsNotRemoved(bool isPrivate)
    {
        Arrange(category: "ignored-category", ignoredPattern: "ignored-category", isPrivate: isPrivate);
        QueueCleanerJob sut = CreateSut();

        await sut.ExecuteAsync();

        await _arrClient.DidNotReceive()
            .ShouldRemoveFromQueue(Arg.Any<InstanceType>(), Arg.Any<QueueRecord>(), Arg.Any<bool>(), Arg.Any<short>());
        _fixture.RemovalQueue.Reader.Count.ShouldBe(0);
        _qbitFixture.Logger.HasLogContaining(LogLevel.Information, "download is ignored").ShouldBeTrue();
    }

    [Fact]
    public async Task ProcessInstance_OtherCategory_ForceImportsAndRemovesAtFailedImportStrikeLimit()
    {
        Arrange(category: "other-category", ignoredPattern: "ignored-category");
        QueueCleanerJob sut = CreateSut();

        await sut.ExecuteAsync();

        await _fixture.ForceImportService.Received(1)
            .TryImportAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>(), Arg.Any<QueueRecord>());
        await _arrClient.Received(1)
            .ShouldRemoveFromQueue(InstanceType.Sonarr, Arg.Any<QueueRecord>(), false, (short)3);
        QueueItemRemoveRequest request = _fixture.RemovalQueue.ShouldHaveSingle();
        request.DeleteReason.ShouldBe(DeleteReason.FailedImport);
    }
}
