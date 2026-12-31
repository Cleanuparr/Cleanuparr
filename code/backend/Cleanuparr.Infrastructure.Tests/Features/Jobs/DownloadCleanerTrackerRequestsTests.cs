using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Cleanuparr.Infrastructure.Features.Jobs;
using Cleanuparr.Infrastructure.Tests.Features.DownloadClient;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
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
    public async Task Execute_WithEnabledUnlinkedConfigForClient_DoesNotRequestTrackers_AndChangesCategory()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddUnlinkedConfig(_fixture.DataContext, enabled: true);
        AllowDryRunWrites();
        QBitServiceFixture qbitFixture = CreateQBitFixture(client);
        qbitFixture.ClientWrapper.GetTorrentContentsAsync(Hash).Returns(Array.Empty<TorrentContent>());
        QBitService service = qbitFixture.CreateSut(client);
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(service);

        DownloadCleaner sut = CreateSut();

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        await qbitFixture.ClientWrapper.DidNotReceive().GetTorrentTrackersAsync(Arg.Any<string>());
        await qbitFixture.ClientWrapper.Received(1)
            .SetTorrentCategoryAsync(Arg.Is<IEnumerable<string>>(h => h.Contains(Hash)), "unlinked");
        await _fixture.EventPublisher.Received(1).PublishCategoryChanged("completed", "unlinked", false);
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
    public async Task Execute_WithSeedingRuleWithoutTrackerPatterns_DoesNotRequestTrackers_AndCleans()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        QBitSeedingRule rule = TestDataContextFactory.AddSeedingRule(
            _fixture.DataContext,
            categories: ["completed"],
            maxRatio: 0,
            minSeedTime: 0);
        MatchEveryDownload(rule);
        AllowDryRunWrites();
        QBitServiceFixture qbitFixture = CreateQBitFixture(client);
        QBitService service = qbitFixture.CreateSut(client);
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(service);

        DownloadCleaner sut = CreateSut();

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        await qbitFixture.ClientWrapper.DidNotReceive().GetTorrentTrackersAsync(Arg.Any<string>());
        await qbitFixture.ClientWrapper.Received(1)
            .DeleteAsync(Arg.Is<IEnumerable<string>>(h => h.Contains(Hash)), true);
        await _fixture.EventPublisher.Received(1)
            .PublishDownloadCleaned(Arg.Any<double>(), Arg.Any<TimeSpan>(), "completed", CleanReason.MaxRatioReached);
    }

    [Fact]
    public async Task Execute_WithSeedingRuleTrackerPatterns_RequestsTrackers_Control()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(
            _fixture.DataContext,
            categories: ["completed"],
            maxRatio: 999,
            minSeedTime: 0,
            trackerPatterns: ["example.com"]);
        QBitServiceFixture qbitFixture = CreateQBitFixture(client);
        QBitService service = qbitFixture.CreateSut(client);
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(service);

        DownloadCleaner sut = CreateSut();

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        await qbitFixture.ClientWrapper.Received(1).GetTorrentTrackersAsync(Hash);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Execute_WithIgnoredDownloadEntry_RequestsTrackers_Control(bool useGeneralConfig)
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(
            _fixture.DataContext,
            categories: ["completed"],
            maxRatio: 999,
            minSeedTime: 0);
        if (useGeneralConfig)
        {
            _fixture.DataContext.GeneralConfigs.First().IgnoredDownloads.Add(Hash);
        }
        else
        {
            _fixture.DataContext.DownloadCleanerConfigs.First().IgnoredDownloads.Add(Hash);
        }
        await _fixture.DataContext.SaveChangesAsync();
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
    public async Task Execute_WithRTorrentAndNoTrackerNeed_DoesNotRequestTrackers_AndDeletes()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(
            _fixture.DataContext,
            typeName: DownloadClientTypeName.rTorrent);
        RTorrentSeedingRule rTorrentRule = new()
        {
            Id = Guid.NewGuid(),
            DownloadClientConfigId = client.Id,
            Name = "completed",
            Categories = ["completed"],
            TrackerPatterns = [],
            PrivacyType = TorrentPrivacyType.Both,
            MaxRatio = 0,
            MinSeedTime = 0,
            MaxSeedTime = -1,
            DeleteSourceFiles = false,
            Action = SeedingRuleAction.Delete,
        };
        _fixture.DataContext.RTorrentSeedingRules.Add(rTorrentRule);
        await _fixture.DataContext.SaveChangesAsync();
        MatchEveryDownload(rTorrentRule);
        AllowDryRunWrites();
        RTorrentServiceFixture rTorrentFixture = new();
        rTorrentFixture.ClientWrapper
            .GetAllTorrentsAsync()
            .Returns(
            [
                new RTorrentTorrent
                {
                    Hash = "HASH1",
                    Name = "Completed Torrent",
                    Label = "completed",
                    State = 1,
                    Complete = 1,
                    IsPrivate = 0,
                }
            ]);
        RTorrentService service = rTorrentFixture.CreateSut(client);
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(service);

        DownloadCleaner sut = CreateSut();

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        await rTorrentFixture.ClientWrapper.DidNotReceive().GetTrackersAsync(Arg.Any<string>());
        await rTorrentFixture.ClientWrapper.Received(1).DeleteTorrentAsync("HASH1");
    }

    private void MatchEveryDownload(ISeedingRule rule)
    {
        _fixture.SeedingRuleEvaluator
            .GetMatchingRule(Arg.Any<ITorrentItemWrapper>(), Arg.Any<IEnumerable<ISeedingRule>>())
            .Returns(rule);
    }

    private void AllowDryRunWrites()
    {
        _fixture.DryRunInterceptor
            .InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .ReturnsForAnyArgs(ci => ci.ArgAt<Func<Task>>(0).Invoke());
    }

    private static QBitServiceFixture CreateQBitFixture(DownloadClientConfig client)
    {
        QBitServiceFixture qbitFixture = new();
        qbitFixture.ClientWrapper.LoginAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(Task.CompletedTask);
        qbitFixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q =>
                q.Filter == TorrentListFilter.Completed || (q.Hashes != null && q.Hashes.Contains(Hash))))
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
