using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using Cleanuparr.Infrastructure.Features.Jobs;
using Cleanuparr.Infrastructure.Tests.Features.DownloadClient;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Newtonsoft.Json.Linq;
using QBittorrent.Client;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs;

[Collection(JobHandlerCollection.Name)]
public sealed class DownloadCleanerTrackerRequestsTests : IDisposable
{
    private const string Hash = "hash1";

    private readonly JobHandlerFixture _fixture;

    public DownloadCleanerTrackerRequestsTests(JobHandlerFixture fixture)
    {
        _fixture = fixture;
        _fixture.RecreateDataContext();
        _fixture.ResetMocks();
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }

    private DownloadCleaner CreateSut()
    {
        return new DownloadCleaner(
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
    }

    [Fact]
    public async Task Execute_WithNoSeedingUnlinkedDeadTorrentRuleOrIgnorePattern_DoesNotRequestTrackers()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        QBitServiceFixture qbitFixture = CreateQBitFixture(client);
        QBitService service = qbitFixture.CreateSut(client);
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(service);

        DownloadCleaner sut = CreateSut();

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        await qbitFixture.ClientWrapper.DidNotReceive().GetTorrentTrackersAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task Execute_WithDisabledUnlinkedAndDeadTorrentConfigs_DoesNotRequestTrackers()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddUnlinkedConfig(_fixture.DataContext, enabled: false);
        TestDataContextFactory.AddDeadTorrentConfig(_fixture.DataContext, enabled: false);
        QBitServiceFixture qbitFixture = CreateQBitFixture(client);
        QBitService service = qbitFixture.CreateSut(client);
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(service);

        DownloadCleaner sut = CreateSut();

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        await qbitFixture.ClientWrapper.DidNotReceive().GetTorrentTrackersAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task Execute_WithEnabledUnlinkedConfigForClient_StillRequestsTrackers_Control()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddUnlinkedConfig(_fixture.DataContext, enabled: true);
        QBitServiceFixture qbitFixture = CreateQBitFixture(client);
        QBitService service = qbitFixture.CreateSut(client);
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(service);

        DownloadCleaner sut = CreateSut();

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        await qbitFixture.ClientWrapper.Received(1).GetTorrentTrackersAsync(Hash);
    }

    [Fact]
    public async Task Execute_WithEnabledDeadTorrentConfigForClient_StillRequestsTrackers_Control()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddDeadTorrentConfig(_fixture.DataContext, enabled: true);
        QBitServiceFixture qbitFixture = CreateQBitFixture(client);
        QBitService service = qbitFixture.CreateSut(client);
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(service);

        DownloadCleaner sut = CreateSut();

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        await qbitFixture.ClientWrapper.Received(1).GetTorrentTrackersAsync(Hash);
    }

    [Fact]
    public async Task Execute_WithSeedingRuleForClient_StillRequestsTrackers_Control()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext, categories: ["completed"]);
        QBitServiceFixture qbitFixture = CreateQBitFixture(client);
        QBitService service = qbitFixture.CreateSut(client);
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(service);

        DownloadCleaner sut = CreateSut();

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        await qbitFixture.ClientWrapper.Received(1).GetTorrentTrackersAsync(Hash);
    }

    private static QBitServiceFixture CreateQBitFixture(DownloadClientConfig client)
    {
        QBitServiceFixture qbitFixture = new();
        qbitFixture.ClientWrapper.LoginAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(Task.CompletedTask);
        qbitFixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Filter == TorrentListFilter.Completed))
            .Returns(
            [
                new TorrentInfo
                {
                    Hash = Hash,
                    Name = "Completed Torrent",
                    Category = "completed",
                    State = TorrentState.Uploading,
                    AdditionalData = new Dictionary<string, JToken>
                    {
                        ["private"] = JToken.FromObject(false)
                    }
                }
            ]);
        qbitFixture.ClientWrapper
            .GetTorrentTrackersAsync(Hash)
            .Returns(Array.Empty<TorrentTracker>());
        return qbitFixture;
    }
}
