using System.Net;
using System.Text;
using System.Text.Json;
using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.Deluge;
using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Cleanuparr.Infrastructure.Features.Jobs;
using Cleanuparr.Infrastructure.Http;
using Cleanuparr.Infrastructure.Tests.Features.DownloadClient;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Newtonsoft.Json.Linq;
using QBittorrent.Client;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs;

[Collection(JobHandlerCollection.Name)]
public sealed class DownloadCleanerVanishedTorrentTests : IDisposable
{
    private const string VanishedHash = "vanished";
    private const string LiveHash = "live";

    private readonly JobHandlerFixture _fixture;

    public DownloadCleanerVanishedTorrentTests(JobHandlerFixture fixture)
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

    private void AllowDryRunWrites()
    {
        _fixture.DryRunInterceptor
            .InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .ReturnsForAnyArgs(ci => ci.ArgAt<Func<Task>>(0).Invoke());
    }

    private void MatchEveryDownload(ISeedingRule rule)
    {
        _fixture.SeedingRuleEvaluator
            .GetMatchingRule(Arg.Any<ITorrentItemWrapper>(), Arg.Any<IEnumerable<ISeedingRule>>())
            .Returns(rule);
    }

    private static TorrentInfo CreateQBitInfo(string hash) => new()
    {
        Hash = hash,
        Name = hash,
        Category = "completed",
        State = TorrentState.Uploading,
        AdditionalData = new Dictionary<string, JToken>
        {
            ["private"] = JToken.FromObject(false)
        }
    };

    private static QBitServiceFixture CreateQBitFixture()
    {
        QBitServiceFixture fixture = new();
        TorrentInfo vanished = CreateQBitInfo(VanishedHash);
        TorrentInfo live = CreateQBitInfo(LiveHash);
        fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Filter == TorrentListFilter.Completed))
            .Returns([vanished, live]);
        fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(VanishedHash)))
            .Returns([]);
        fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(LiveHash)))
            .Returns([live]);
        fixture.ClientWrapper.LoginAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(Task.CompletedTask);
        return fixture;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QBitDeleteRule_SkipsVanishedTorrent_AndCleansLiveTorrent(bool trackersRequested)
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        QBitSeedingRule rule = TestDataContextFactory.AddSeedingRule(
            _fixture.DataContext,
            categories: ["completed"],
            maxRatio: 0,
            minSeedTime: 0,
            deleteSourceFiles: false);
        rule.TrackerPatterns = trackersRequested ? ["tracker.example"] : [];
        _fixture.DataContext.SaveChanges();
        MatchEveryDownload(rule);
        AllowDryRunWrites();
        QBitServiceFixture qbitFixture = CreateQBitFixture();
        qbitFixture.ClientWrapper
            .GetTorrentTrackersAsync(Arg.Any<string>())
            .Returns([new TorrentTracker { Url = "https://tracker.example/announce" }]);
        QBitService service = qbitFixture.CreateSut(client);
        _fixture.DownloadServiceFactory.GetDownloadService(Arg.Any<DownloadClientConfig>()).Returns(service);

        DownloadCleaner sut = CreateSut();

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        await qbitFixture.ClientWrapper.DidNotReceive()
            .DeleteAsync(Arg.Is<IEnumerable<string>>(h => h.Contains(VanishedHash)), Arg.Any<bool>());
        await qbitFixture.ClientWrapper.Received(1)
            .DeleteAsync(Arg.Is<IEnumerable<string>>(h => h.Contains(LiveHash)), Arg.Any<bool>());
        await qbitFixture.ClientWrapper.DidNotReceive().GetTorrentContentsAsync(Arg.Any<string>());
        await _fixture.EventPublisher.Received(1)
            .PublishDownloadCleaned(Arg.Any<double>(), Arg.Any<TimeSpan>(), "completed", CleanReason.MaxRatioReached);
    }

    [Fact]
    public async Task QBitStopRule_SkipsVanishedTorrent_AndStopsLiveTorrent()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        QBitSeedingRule rule = TestDataContextFactory.AddSeedingRule(
            _fixture.DataContext,
            categories: ["completed"],
            maxRatio: 0,
            minSeedTime: 0,
            action: SeedingRuleAction.Stop);
        MatchEveryDownload(rule);
        AllowDryRunWrites();
        QBitServiceFixture qbitFixture = CreateQBitFixture();
        QBitService service = qbitFixture.CreateSut(client);
        _fixture.DownloadServiceFactory.GetDownloadService(Arg.Any<DownloadClientConfig>()).Returns(service);

        DownloadCleaner sut = CreateSut();

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        await qbitFixture.ClientWrapper.DidNotReceive()
            .PauseAsync(Arg.Is<IEnumerable<string>>(h => h.Contains(VanishedHash)));
        await qbitFixture.ClientWrapper.Received(1)
            .PauseAsync(Arg.Is<IEnumerable<string>>(h => h.Contains(LiveHash)));
        await qbitFixture.ClientWrapper.DidNotReceive().GetTorrentContentsAsync(Arg.Any<string>());
        await _fixture.EventPublisher.Received(1)
            .PublishDownloadStopped(Arg.Any<double>(), Arg.Any<TimeSpan>(), "completed", CleanReason.MaxRatioReached);
    }

    [Fact]
    public async Task QBitUnlinkedCategory_SkipsVanishedTorrent_AndMovesLiveTorrent()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddUnlinkedConfig(_fixture.DataContext, enabled: true);
        AllowDryRunWrites();
        QBitServiceFixture qbitFixture = CreateQBitFixture();
        qbitFixture.ClientWrapper
            .GetTorrentContentsAsync(Arg.Any<string>())
            .Returns(Array.Empty<TorrentContent>());
        QBitService service = qbitFixture.CreateSut(client);
        _fixture.DownloadServiceFactory.GetDownloadService(Arg.Any<DownloadClientConfig>()).Returns(service);

        DownloadCleaner sut = CreateSut();

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        _fixture.UnlinkedLogger.HasNoLogContaining(LogLevel.Error, "Failed to process unlinked downloads for").ShouldBeTrue();
        await qbitFixture.ClientWrapper.DidNotReceive()
            .SetTorrentCategoryAsync(Arg.Is<IEnumerable<string>>(h => h.Contains(VanishedHash)), Arg.Any<string>());
        await qbitFixture.ClientWrapper.Received(1)
            .SetTorrentCategoryAsync(Arg.Is<IEnumerable<string>>(h => h.Contains(LiveHash)), "unlinked");
        await qbitFixture.ClientWrapper.Received(1).GetTorrentContentsAsync(LiveHash);
        await _fixture.EventPublisher.Received(1).PublishCategoryChanged("completed", "unlinked", false);
    }

    [Fact]
    public async Task QBitUnlinkedTag_SkipsVanishedTorrent_AndTagsLiveTorrent()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddUnlinkedConfig(_fixture.DataContext, enabled: true, useTag: true);
        AllowDryRunWrites();
        QBitServiceFixture qbitFixture = CreateQBitFixture();
        qbitFixture.ClientWrapper
            .GetTorrentContentsAsync(Arg.Any<string>())
            .Returns(Array.Empty<TorrentContent>());
        QBitService service = qbitFixture.CreateSut(client);
        _fixture.DownloadServiceFactory.GetDownloadService(Arg.Any<DownloadClientConfig>()).Returns(service);

        DownloadCleaner sut = CreateSut();

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        _fixture.UnlinkedLogger.HasNoLogContaining(LogLevel.Error, "Failed to process unlinked downloads for").ShouldBeTrue();
        await qbitFixture.ClientWrapper.DidNotReceive()
            .AddTorrentTagAsync(Arg.Is<IEnumerable<string>>(h => h.Contains(VanishedHash)), Arg.Any<string>());
        await qbitFixture.ClientWrapper.Received(1)
            .AddTorrentTagAsync(Arg.Is<IEnumerable<string>>(h => h.Contains(LiveHash)), "unlinked");
        await qbitFixture.ClientWrapper.Received(1).GetTorrentContentsAsync(LiveHash);
        await _fixture.EventPublisher.Received(1).PublishCategoryChanged("completed", "unlinked", true);
    }

    [Fact]
    public async Task RTorrentDeleteRule_SkipsVanishedTorrent_AndCleansLiveTorrent()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(
            _fixture.DataContext,
            typeName: DownloadClientTypeName.rTorrent);
        RTorrentSeedingRule rule = AddRTorrentRule(client, maxRatio: 0);
        MatchEveryDownload(rule);
        AllowDryRunWrites();
        RTorrentServiceFixture rTorrentFixture = CreateRTorrentFixture(client);
        rTorrentFixture.ClientWrapper
            .DeleteTorrentAsync("VANISHED")
            .ThrowsAsync(new RTorrentClientException("XML-RPC fault: Could not find info-hash."));
        RTorrentService service = rTorrentFixture.CreateSut(client);
        _fixture.DownloadServiceFactory.GetDownloadService(Arg.Any<DownloadClientConfig>()).Returns(service);

        DownloadCleaner sut = CreateSut();

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        await rTorrentFixture.ClientWrapper.Received(1).DeleteTorrentAsync("LIVE");
        await _fixture.EventPublisher.Received(1)
            .PublishDownloadCleaned(Arg.Any<double>(), Arg.Any<TimeSpan>(), "completed", CleanReason.MaxRatioReached);
        _fixture.SeedingRulesLogger.HasNoLogContaining(LogLevel.Error, "failed to clean download").ShouldBeTrue();
    }

    [Fact]
    public async Task RTorrentUnlinkedCategory_SkipsVanishedTorrent_AndMovesLiveTorrent()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(
            _fixture.DataContext,
            typeName: DownloadClientTypeName.rTorrent);
        TestDataContextFactory.AddUnlinkedConfig(_fixture.DataContext, enabled: true);
        AllowDryRunWrites();
        RTorrentServiceFixture rTorrentFixture = CreateRTorrentFixture(client);
        rTorrentFixture.ClientWrapper
            .SetLabelAsync("VANISHED", Arg.Any<string>())
            .ThrowsAsync(new RTorrentClientException("XML-RPC fault: Could not find info-hash."));
        RTorrentService service = rTorrentFixture.CreateSut(client);
        _fixture.DownloadServiceFactory.GetDownloadService(Arg.Any<DownloadClientConfig>()).Returns(service);

        DownloadCleaner sut = CreateSut();

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        await rTorrentFixture.ClientWrapper.Received(1).SetLabelAsync("LIVE", "unlinked");
        await _fixture.EventPublisher.Received(1).PublishCategoryChanged("completed", "unlinked", false);
        _fixture.UnlinkedLogger.HasNoLogContaining(LogLevel.Error, "Failed to process unlinked downloads for").ShouldBeTrue();
        _fixture.UnlinkedLogger.HasNoLogContaining(LogLevel.Error, "failed to find torrent files for").ShouldBeTrue();
    }

    [Fact]
    public async Task RTorrentUnlinkedFloodTag_SkipsVanishedTorrent_AndTagsLiveTorrent()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(
            _fixture.DataContext,
            typeName: DownloadClientTypeName.rTorrent);
        client.UseFloodTags = true;
        _fixture.DataContext.SaveChanges();
        TestDataContextFactory.AddUnlinkedConfig(_fixture.DataContext, enabled: true, useTag: true);
        AllowDryRunWrites();
        RTorrentServiceFixture rTorrentFixture = CreateRTorrentFixture(client);
        rTorrentFixture.ClientWrapper
            .GetLabelAsync("VANISHED")
            .ThrowsAsync(new RTorrentClientException("XML-RPC fault: Could not find info-hash."));
        rTorrentFixture.ClientWrapper.GetLabelAsync("LIVE").Returns("completed");
        RTorrentService service = rTorrentFixture.CreateSut(client);
        _fixture.DownloadServiceFactory.GetDownloadService(Arg.Any<DownloadClientConfig>()).Returns(service);

        DownloadCleaner sut = CreateSut();

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        await rTorrentFixture.ClientWrapper.Received(1).SetLabelAsync("LIVE", "completed,unlinked");
        await _fixture.EventPublisher.Received(1).PublishCategoryChanged("completed", "unlinked", true);
        _fixture.UnlinkedLogger.HasNoLogContaining(LogLevel.Error, "Failed to process unlinked downloads for").ShouldBeTrue();
    }

    [Fact]
    public async Task RTorrentTrackerLookup_SkipsVanishedTorrent_AndCleansLiveTorrent()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(
            _fixture.DataContext,
            typeName: DownloadClientTypeName.rTorrent);
        RTorrentSeedingRule rule = AddRTorrentRule(client, maxRatio: 0, trackerPatterns: ["tracker.example"]);
        MatchEveryDownload(rule);
        AllowDryRunWrites();
        RTorrentServiceFixture rTorrentFixture = CreateRTorrentFixture(client);
        rTorrentFixture.ClientWrapper
            .GetTrackersAsync("VANISHED")
            .ThrowsAsync(new RTorrentClientException("XML-RPC fault: Could not find info-hash."));
        rTorrentFixture.ClientWrapper
            .GetTrackersAsync("LIVE")
            .Returns(new List<string> { "http://tracker.example/announce" });
        RTorrentService service = rTorrentFixture.CreateSut(client);
        _fixture.DownloadServiceFactory.GetDownloadService(Arg.Any<DownloadClientConfig>()).Returns(service);

        DownloadCleaner sut = CreateSut();

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        await rTorrentFixture.ClientWrapper.Received(1).DeleteTorrentAsync("LIVE");
        await _fixture.EventPublisher.Received(1)
            .PublishDownloadCleaned(Arg.Any<double>(), Arg.Any<TimeSpan>(), "completed", CleanReason.MaxRatioReached);
    }

    [Fact]
    public async Task DelugeDeleteRule_SkipsVanishedTorrent_AndCleansLiveTorrent()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(
            _fixture.DataContext,
            typeName: DownloadClientTypeName.Deluge);
        DelugeSeedingRule rule = AddDelugeRule(client, SeedingRuleAction.Delete);
        MatchEveryDownload(rule);
        AllowDryRunWrites();
        DelugeService service = CreateDelugeService(client, (method, parameters) => method switch
        {
            "core.remove_torrents" => DelugeRemoveResponse(parameters),
            _ => DelugeBaselineResponse(method)
        });
        _fixture.DownloadServiceFactory.GetDownloadService(Arg.Any<DownloadClientConfig>()).Returns(service);

        DownloadCleaner sut = CreateSut();

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        await _fixture.EventPublisher.Received(1)
            .PublishDownloadCleaned(Arg.Any<double>(), Arg.Any<TimeSpan>(), "completed", CleanReason.MaxRatioReached);
        _fixture.SeedingRulesLogger.HasNoLogContaining(LogLevel.Error, "failed to clean download").ShouldBeTrue();
    }

    [Fact]
    public async Task DelugeStopRule_SkipsVanishedTorrent_AndStopsLiveTorrent()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(
            _fixture.DataContext,
            typeName: DownloadClientTypeName.Deluge);
        DelugeSeedingRule rule = AddDelugeRule(client, SeedingRuleAction.Stop);
        MatchEveryDownload(rule);
        AllowDryRunWrites();
        DelugeService service = CreateDelugeService(client, (method, parameters) => method switch
        {
            "core.pause_torrents" => DelugePauseResponse(parameters),
            _ => DelugeBaselineResponse(method)
        });
        _fixture.DownloadServiceFactory.GetDownloadService(Arg.Any<DownloadClientConfig>()).Returns(service);

        DownloadCleaner sut = CreateSut();

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        await _fixture.EventPublisher.Received(1)
            .PublishDownloadStopped(Arg.Any<double>(), Arg.Any<TimeSpan>(), "completed", CleanReason.MaxRatioReached);
        _fixture.SeedingRulesLogger.HasNoLogContaining(LogLevel.Error, "failed to clean download").ShouldBeTrue();
    }

    [Fact]
    public async Task DelugeUnlinkedLabel_SkipsVanishedTorrent_AndMovesLiveTorrent()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(
            _fixture.DataContext,
            typeName: DownloadClientTypeName.Deluge);
        TestDataContextFactory.AddUnlinkedConfig(_fixture.DataContext, enabled: true);
        AllowDryRunWrites();
        DelugeService service = CreateDelugeService(client, (method, parameters) => method switch
        {
            "label.get_labels" => DelugeResultResponse("""["completed", "unlinked"]"""),
            "web.get_torrent_files" => DelugeResultResponse("""{"type": "dir", "contents": {}}"""),
            "label.set_torrent" => DelugeSetLabelResponse(parameters),
            _ => DelugeBaselineResponse(method)
        });
        _fixture.DownloadServiceFactory.GetDownloadService(Arg.Any<DownloadClientConfig>()).Returns(service);

        DownloadCleaner sut = CreateSut();

        await _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

        await _fixture.EventPublisher.Received(1).PublishCategoryChanged("completed", "unlinked", false);
        _fixture.UnlinkedLogger.HasNoLogContaining(LogLevel.Error, "Failed to process unlinked downloads for").ShouldBeTrue();
        _fixture.UnlinkedLogger.HasNoLogContaining(LogLevel.Error, "failed to find torrent files for").ShouldBeTrue();
    }

    private DelugeService CreateDelugeService(
        DownloadClientConfig client,
        Func<string, JsonElement, string> respond)
    {
        FakeHttpMessageHandler handler = new();
        handler.SetupResponse(async (request, cancellationToken) =>
        {
            string body = await request.Content!.ReadAsStringAsync(cancellationToken);
            using JsonDocument document = JsonDocument.Parse(body);
            string method = document.RootElement.GetProperty("method").GetString()!;
            JsonElement parameters = document.RootElement.GetProperty("params");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(respond(method, parameters), Encoding.UTF8, "application/json")
            };
        });

        IDynamicHttpClientProvider provider = Substitute.For<IDynamicHttpClientProvider>();
        provider.CreateClient(Arg.Any<DownloadClientConfig>()).Returns(new HttpClient(handler));

        return new DelugeService(
            Substitute.For<ILogger<DelugeService>>(),
            _fixture.DryRunInterceptor,
            provider,
            client);
    }

    private static string DelugeBaselineResponse(string method) => method switch
    {
        "auth.login" => DelugeResultResponse("true"),
        "web.connected" => DelugeResultResponse("true"),
        "core.get_torrents_status" => """
            {"id": 1, "error": null, "result": {
                "vanished": {"hash": "vanished", "name": "Vanished", "state": "Seeding", "is_finished": true, "ratio": 0.0, "seeding_time": 3600, "label": "completed", "trackers": [], "download_location": "/downloads"},
                "live": {"hash": "live", "name": "Live", "state": "Seeding", "is_finished": true, "ratio": 0.0, "seeding_time": 3600, "label": "completed", "trackers": [], "download_location": "/downloads"}
            }}
            """,
        _ => throw new InvalidOperationException($"unexpected Deluge method {method}")
    };

    private static string DelugeResultResponse(string resultJson) =>
        $$"""{"id": 1, "error": null, "result": {{resultJson}}}""";

    private static string DelugeErrorResponse(string message)
    {
        return JsonSerializer.Serialize(new
        {
            id = 1,
            result = (object?)null,
            error = new { message, code = 4 }
        });
    }

    private static string DelugeRemoveResponse(JsonElement parameters)
    {
        List<string> hashes = parameters[0].EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToList();

        if (!hashes.Contains(VanishedHash))
        {
            return DelugeResultResponse("[]");
        }

        return DelugeResultResponse($$"""[["{{VanishedHash}}", "torrent_id {{VanishedHash}} not in session."]]""");
    }

    private static string DelugePauseResponse(JsonElement parameters)
    {
        List<string> hashes = parameters[0].EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToList();

        if (!hashes.Contains(VanishedHash))
        {
            return DelugeResultResponse("[]");
        }

        return DelugeErrorResponse(
            "Failure: [Failure instance: Traceback (failure with no frames): <class 'deluge.error.WrappedException'>: 'vanished'\nKeyError: 'vanished'\n\n]");
    }

    private static string DelugeSetLabelResponse(JsonElement parameters)
    {
        string hash = parameters[0].GetString() ?? string.Empty;

        if (hash == VanishedHash)
        {
            return DelugeErrorResponse(
                "Failure: [Failure instance: Traceback (failure with no frames): <class 'deluge.error.WrappedException'>: Unknown Torrent\nException: Unknown Torrent\n\n]");
        }

        return DelugeResultResponse("null");
    }

    private DelugeSeedingRule AddDelugeRule(DownloadClientConfig client, SeedingRuleAction action)
    {
        DelugeSeedingRule rule = new()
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
            Action = action,
        };
        _fixture.DataContext.DelugeSeedingRules.Add(rule);
        _fixture.DataContext.SaveChanges();
        return rule;
    }

    private RTorrentSeedingRule AddRTorrentRule(
        DownloadClientConfig client,
        double maxRatio,
        List<string>? trackerPatterns = null)
    {
        RTorrentSeedingRule rule = new()
        {
            Id = Guid.NewGuid(),
            DownloadClientConfigId = client.Id,
            Name = "completed",
            Categories = ["completed"],
            TrackerPatterns = trackerPatterns ?? [],
            PrivacyType = TorrentPrivacyType.Both,
            MaxRatio = maxRatio,
            MinSeedTime = 0,
            MaxSeedTime = -1,
            DeleteSourceFiles = false,
            Action = SeedingRuleAction.Delete,
        };
        _fixture.DataContext.RTorrentSeedingRules.Add(rule);
        _fixture.DataContext.SaveChanges();
        return rule;
    }

    private static RTorrentServiceFixture CreateRTorrentFixture(DownloadClientConfig client)
    {
        RTorrentServiceFixture fixture = new();
        fixture.ClientWrapper
            .GetAllTorrentsAsync()
            .Returns(
            [
                new RTorrentTorrent
                {
                    Hash = "VANISHED",
                    Name = "Vanished Torrent",
                    Label = "completed",
                    State = 1,
                    Complete = 1,
                    IsPrivate = 0,
                },
                new RTorrentTorrent
                {
                    Hash = "LIVE",
                    Name = "Live Torrent",
                    Label = "completed",
                    State = 1,
                    Complete = 1,
                    IsPrivate = 0,
                }
            ]);
        fixture.ClientWrapper
            .GetTorrentFilesAsync(Arg.Any<string>())
            .Returns(new List<RTorrentFile>());
        fixture.ClientWrapper.GetLabelAsync("LIVE").Returns("completed");
        return fixture;
    }
}
