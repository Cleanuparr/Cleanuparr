using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Events.Interfaces;
using Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Cleanuparr.Infrastructure.Features.Files;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Infrastructure.Services;
using Cleanuparr.Infrastructure.Services.Interfaces;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs;

public sealed class SeedingRulesCleanupServiceTests : IDisposable
{
    public interface IPlainSeedingClient : ISeedingCleanupCapable
    {
    }

    public interface IFilteringSeedingClient : ISeedingFilterCapable
    {
    }

    public interface IUnlinkedSeedingClient : ISeedingCleanupCapable, IUnlinkedCapable
    {
    }

    private readonly DataContext _dataContext;
    private readonly ISeedingRuleEvaluator _seedingRuleEvaluator;
    private readonly IDryRunInterceptor _dryRunInterceptor;
    private readonly IEventPublisher _eventPublisher;
    private readonly ILogger<SeedingRulesCleanupService> _logger;
    private readonly IHardLinkScanner _hardLinkScanner;
    private readonly IHardLinkFileService _hardLinkFileService;
    private readonly DownloadClientConfig _clientConfig;
    private readonly SeedingRulesCleanupService _sut;

    public SeedingRulesCleanupServiceTests()
    {
        _dataContext = TestDataContextFactory.Create(seedData: false);
        _seedingRuleEvaluator = new SeedingRuleEvaluator();
        _dryRunInterceptor = Substitute.For<IDryRunInterceptor>();
        _eventPublisher = Substitute.For<IEventPublisher>();
        _logger = Substitute.For<ILogger<SeedingRulesCleanupService>>();
        _hardLinkScanner = Substitute.For<IHardLinkScanner>();
        _hardLinkFileService = Substitute.For<IHardLinkFileService>();

        _dryRunInterceptor
            .InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .Returns(call => call.ArgAt<Func<Task>>(0).Invoke());

        _clientConfig = new DownloadClientConfig
        {
            Id = Guid.NewGuid(),
            Name = "Test client",
            TypeName = DownloadClientTypeName.qBittorrent,
            Type = DownloadClientType.Torrent,
            Enabled = true,
            Host = new Uri("http://localhost:8080"),
        };
        _dataContext.DownloadClients.Add(_clientConfig);
        _dataContext.SaveChanges();

        _sut = new SeedingRulesCleanupService(
            _logger,
            _seedingRuleEvaluator,
            _dryRunInterceptor,
            _eventPublisher,
            TimeProvider.System,
            _hardLinkScanner,
            _hardLinkFileService);
    }

    private async Task CleanAsync(
        ISeedingCleanupCapable downloadService,
        List<ITorrentItemWrapper> clientDownloads,
        CancellationToken cancellationToken = default)
    {
        DownloadCleanerClientSettingsSnapshot settings = await _dataContext.LoadSettingsAsync(downloadService, cancellationToken);
        await _sut.CleanAsync(downloadService, clientDownloads, settings, cancellationToken);
    }

    public void Dispose()
    {
        _dataContext.Dispose();
        GC.SuppressFinalize(this);
    }

    private QBitSeedingRule AddRule(
        string category = "movies",
        TorrentPrivacyType privacyType = TorrentPrivacyType.Both,
        SeedingRuleAction action = SeedingRuleAction.Delete,
        bool deleteSourceFiles = false,
        int minSeeders = 0,
        int maxInactiveDays = -1,
        double maxRatio = 0,
        double minSeedTime = 0,
        double maxSeedTime = -1)
    {
        QBitSeedingRule rule = new()
        {
            Name = category,
            Categories = [category],
            PrivacyType = privacyType,
            MaxRatio = maxRatio,
            MinSeedTime = minSeedTime,
            MaxSeedTime = maxSeedTime,
            DeleteSourceFiles = deleteSourceFiles,
            Action = action,
            MinSeeders = minSeeders,
            MaxInactiveDays = maxInactiveDays,
            DownloadClientConfigId = _clientConfig.Id,
        };
        _dataContext.QBitSeedingRules.Add(rule);
        _dataContext.SaveChanges();
        return rule;
    }

    private void AddUnlinkedConfig(
        bool enabled = true,
        bool recheckHardLinksBeforeCleanup = true,
        string targetCategory = "unlinked",
        List<string>? ignoredRootDirs = null)
    {
        _dataContext.UnlinkedConfigs.Add(new UnlinkedConfig
        {
            DownloadClientConfigId = _clientConfig.Id,
            Enabled = enabled,
            RecheckHardLinksBeforeCleanup = recheckHardLinksBeforeCleanup,
            TargetCategory = targetCategory,
            Categories = ["movies"],
            IgnoredRootDirs = ignoredRootDirs ?? [],
        });
        _dataContext.SaveChanges();
    }

    private IUnlinkedSeedingClient CreateUnlinkedClient()
    {
        IUnlinkedSeedingClient client = Substitute.For<IUnlinkedSeedingClient>();
        client.ClientConfig.Returns(_clientConfig);
        return client;
    }

    private void ScannerReturns(bool hasHardlinks, bool hasErrors) =>
        _hardLinkScanner
            .ScanForHardLinksAsync(Arg.Any<IUnlinkedCapable>(), Arg.Any<ITorrentItemWrapper>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns((hasHardlinks, hasErrors));

    private IPlainSeedingClient CreateClient()
    {
        IPlainSeedingClient client = Substitute.For<IPlainSeedingClient>();
        client.ClientConfig.Returns(_clientConfig);
        return client;
    }

    private static ITorrentItemWrapper CreateTorrent(
        string hash = "hash1",
        string category = "movies",
        bool isPrivate = false,
        int? seederCount = null,
        DateTime? lastActivity = null,
        bool isStopped = false,
        double ratio = 2.0,
        double seedingHours = 10,
        string[]? tags = null)
    {
        ITorrentItemWrapper torrent = Substitute.For<ITorrentItemWrapper>();
        torrent.DownloadId.Returns(hash);
        torrent.Name.Returns($"Test {hash}");
        torrent.Category.Returns(category);
        torrent.IsPrivate.Returns(isPrivate);
        torrent.Ratio.Returns(ratio);
        torrent.SeedingTimeSeconds.Returns((long)TimeSpan.FromHours(seedingHours).TotalSeconds);
        torrent.SeederCount.Returns(seederCount);
        torrent.LastActivityTime.Returns(lastActivity);
        torrent.IsStopped.Returns(isStopped);
        torrent.TrackerDomains.Returns(Array.Empty<string>());
        torrent.Tags.Returns(tags ?? []);
        return torrent;
    }

    private static string[] DeletedHashes(IPlainSeedingClient client) =>
        client.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IDownloadService.DeleteDownload))
            .Select(call => ((IDownloadItem)call.GetArguments()[0]!).DownloadId)
            .ToArray();

    [Fact]
    public async Task NoSeedingRules_DoesNothing_AndLogsDebug()
    {
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent()]);

        DeletedHashes(client).ShouldBeEmpty();
        _logger.HasLogContaining(LogLevel.Debug, "No seeding rules found for").ShouldBeTrue();
    }

    [Fact]
    public async Task NoMatchingCategory_DoesNotEvaluate()
    {
        AddRule("movies");
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(category: "music")]);

        DeletedHashes(client).ShouldBeEmpty();
        _logger.HasLogContaining(LogLevel.Information, "Evaluating").ShouldBeFalse();
    }

    [Fact]
    public async Task DefaultFilter_KeepsOnlyDownloadsInRuleCategories()
    {
        AddRule("movies");
        AddRule("tv");
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client,
        [
            CreateTorrent("hash1", "movies"),
            CreateTorrent("hash2", "tv"),
            CreateTorrent("hash3", "music"),
        ]);

        DeletedHashes(client).ShouldBe(["hash1", "hash2"], ignoreOrder: true);
        _logger.HasLogContaining(LogLevel.Information, "Evaluating").ShouldBeTrue();
    }

    [Fact]
    public async Task DefaultFilter_IsCaseInsensitive()
    {
        AddRule("movies");
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent("hash1", "Movies")]);

        DeletedHashes(client).ShouldBe(["hash1"]);
    }

    [Fact]
    public async Task DefaultFilter_MatchesRTorrentFloodTag()
    {
        AddRule("sonarr");
        IPlainSeedingClient client = CreateClient();
        RTorrentItemWrapper torrent = new(
            new RTorrentTorrent { Hash = "HASH1", Name = "Torrent 1", Label = "TrackerName%20API,example,sonarr" },
            null,
            TimeProvider.System,
            true);

        await CleanAsync(client, [torrent]);

        DeletedHashes(client).ShouldBe(["HASH1"]);
    }

    [Fact]
    public async Task FilterCapableClient_UsesItsOwnFilter_InsteadOfTheDefault()
    {
        QBitSeedingRule rule = AddRule("movies");
        IFilteringSeedingClient client = Substitute.For<IFilteringSeedingClient>();
        client.ClientConfig.Returns(_clientConfig);
        ITorrentItemWrapper kept = CreateTorrent("hash1", "movies");
        ITorrentItemWrapper dropped = CreateTorrent("hash2", "movies");
        List<ITorrentItemWrapper> downloads = [kept, dropped];
        client.FilterDownloadsToBeCleaned(downloads, Arg.Any<List<ISeedingRule>>()).Returns([kept]);

        await CleanAsync(client, downloads);

        client.Received(1).FilterDownloadsToBeCleaned(
            downloads,
            Arg.Is<List<ISeedingRule>>(rules => rules.Count == 1 && rules[0].Id == rule.Id));
        await client.Received(1).DeleteDownload(kept, false);
        await client.DidNotReceive().DeleteDownload(dropped, Arg.Any<bool>());
    }

    [Fact]
    public async Task FilterThrows_LogsError()
    {
        AddRule("movies");
        IFilteringSeedingClient client = Substitute.For<IFilteringSeedingClient>();
        client.ClientConfig.Returns(_clientConfig);
        client.FilterDownloadsToBeCleaned(default, default!).ReturnsForAnyArgs(_ => throw new Exception("Filter failed"));

        await CleanAsync(client, [CreateTorrent()]);

        _logger.HasLogContaining(LogLevel.Error, "Failed to clean downloads for").ShouldBeTrue();
    }

    [Fact]
    public async Task DownloadWithoutId_IsSkipped()
    {
        AddRule("movies");
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(hash: "")]);

        DeletedHashes(client).ShouldBeEmpty();
    }

    [Fact]
    public async Task DeleteRule_DeletesWithTheRuleSourceFilesSetting()
    {
        AddRule("movies", deleteSourceFiles: true);
        IPlainSeedingClient client = CreateClient();
        ITorrentItemWrapper torrent = CreateTorrent();

        await CleanAsync(client, [torrent]);

        await client.Received(1).DeleteDownload(torrent, true);
        await client.DidNotReceive().StopDownload(Arg.Any<IDownloadItem>());
        await _eventPublisher.Received(1).PublishDownloadCleaned(
            2.0, TimeSpan.FromHours(10), "movies", CleanReason.MaxRatioReached);
        _logger.HasLogContaining(LogLevel.Information, "download cleaned").ShouldBeTrue();
    }

    [Theory]
    [InlineData(null, "http://localhost:8080/")]
    [InlineData("https://client.example.com", "https://client.example.com/")]
    public async Task Clean_PublishesExternalOrInternalClientUrlInContext(string? externalUrl, string expectedUrl)
    {
        _clientConfig.ExternalUrl = externalUrl is null ? null : new Uri(externalUrl);
        _dataContext.SaveChanges();
        AddRule("movies");
        IPlainSeedingClient client = CreateClient();
        Uri? capturedUrl = null;
        _eventPublisher
            .When(publisher => publisher.PublishDownloadCleaned(
                Arg.Any<double>(), Arg.Any<TimeSpan>(), Arg.Any<string>(), Arg.Any<CleanReason>()))
            .Do(_ => capturedUrl = ContextProvider.Get<Uri>(ContextProvider.Keys.DownloadClientUrl));

        await _sut.CleanAsync(client, [CreateTorrent()]);

        capturedUrl.ShouldBe(new Uri(expectedUrl));
    }

    [Fact]
    public async Task StopRule_StopsTheDownload_AndPublishesStopped()
    {
        AddRule("movies", action: SeedingRuleAction.Stop);
        IPlainSeedingClient client = CreateClient();
        ITorrentItemWrapper torrent = CreateTorrent();

        await CleanAsync(client, [torrent]);

        await client.Received(1).StopDownload(torrent);
        await client.DidNotReceive().DeleteDownload(Arg.Any<IDownloadItem>(), Arg.Any<bool>());
        await _eventPublisher.Received(1).PublishDownloadStopped(
            2.0, TimeSpan.FromHours(10), "movies", CleanReason.MaxRatioReached);
        _logger.HasLogContaining(LogLevel.Information, "download stopped").ShouldBeTrue();
    }

    [Fact]
    public async Task StopRule_SkipsStoppedTorrent()
    {
        AddRule("movies", action: SeedingRuleAction.Stop);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(isStopped: true)]);

        await client.DidNotReceive().StopDownload(Arg.Any<IDownloadItem>());
        await client.DidNotReceive().DeleteDownload(Arg.Any<IDownloadItem>(), Arg.Any<bool>());
    }

    [Fact]
    public async Task DeleteRule_DeletesStoppedTorrent()
    {
        AddRule("movies");
        IPlainSeedingClient client = CreateClient();
        ITorrentItemWrapper torrent = CreateTorrent(isStopped: true);

        await CleanAsync(client, [torrent]);

        await client.Received(1).DeleteDownload(torrent, false);
    }

    [Fact]
    public async Task UnknownRuleAction_LeavesTheDownloadAlone_AndLogsWarning()
    {
        AddRule("movies");
        _dataContext.Database.ExecuteSqlRaw("""UPDATE "QBitSeedingRules" SET "Action" = 'fromthefuture'""");
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent()]);

        await client.DidNotReceive().StopDownload(Arg.Any<IDownloadItem>());
        await client.DidNotReceive().DeleteDownload(Arg.Any<IDownloadItem>(), Arg.Any<bool>());
        _logger.HasLogContaining(LogLevel.Warning, "Skipping seeding rule with an action this version does not know").ShouldBeTrue();
    }

    [Fact]
    public async Task ClientDeleteThrows_LogsError_AndContinuesWithTheNextDownload()
    {
        AddRule("movies");
        IPlainSeedingClient client = CreateClient();
        ITorrentItemWrapper failing = CreateTorrent("hash1");
        ITorrentItemWrapper working = CreateTorrent("hash2");
        client.DeleteDownload(failing, Arg.Any<bool>()).ThrowsAsync(new Exception("Delete failed"));

        await CleanAsync(client, [failing, working]);

        _logger.HasLogContaining(LogLevel.Error, "failed to clean download").ShouldBeTrue();
        await client.Received(1).DeleteDownload(working, false);
        await _eventPublisher.Received(1).PublishDownloadCleaned(
            Arg.Any<double>(), Arg.Any<TimeSpan>(), Arg.Any<string>(), Arg.Any<CleanReason>());
    }

    [Fact]
    public async Task StopRule_InterceptsAStopDownloadCall()
    {
        AddRule("movies", action: SeedingRuleAction.Stop);

        await CleanAsync(CreateClient(), [CreateTorrent()]);

        await _dryRunInterceptor.Received(1).InterceptAsync(
            Arg.Any<Func<Task>>(),
            Arg.Is<string?>(expression => expression != null && expression.Contains("StopDownload(")));
    }

    [Fact]
    public async Task DeleteRule_InterceptsADeleteDownloadCall()
    {
        AddRule("movies");

        await CleanAsync(CreateClient(), [CreateTorrent()]);

        await _dryRunInterceptor.Received(1).InterceptAsync(
            Arg.Any<Func<Task>>(),
            Arg.Is<string?>(expression => expression != null && expression.Contains("DeleteDownload(")));
    }

    [Fact]
    public async Task SkipsPrivateTorrent_WhenRuleIsPublicOnly()
    {
        AddRule("movies", TorrentPrivacyType.Public);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(isPrivate: true)]);

        DeletedHashes(client).ShouldBeEmpty();
    }

    [Fact]
    public async Task CleansPublicTorrent_WhenRuleIsPublicOnly()
    {
        AddRule("movies", TorrentPrivacyType.Public);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(isPrivate: false)]);

        DeletedHashes(client).ShouldBe(["hash1"]);
    }

    [Fact]
    public async Task SkipsPublicTorrent_WhenRuleIsPrivateOnly()
    {
        AddRule("movies", TorrentPrivacyType.Private);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(isPrivate: false)]);

        DeletedHashes(client).ShouldBeEmpty();
    }

    [Fact]
    public async Task CleansPrivateTorrent_WhenRuleIsPrivateOnly()
    {
        AddRule("movies", TorrentPrivacyType.Private);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(isPrivate: true)]);

        DeletedHashes(client).ShouldBe(["hash1"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CleansTorrent_WhenRuleIsBoth(bool isPrivate)
    {
        AddRule("movies", TorrentPrivacyType.Both);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(isPrivate: isPrivate)]);

        DeletedHashes(client).ShouldBe(["hash1"]);
    }

    [Fact]
    public async Task MatchesCorrectRule_WhenMultipleRulesForSameCategory()
    {
        AddRule("movies", TorrentPrivacyType.Public);
        AddRule("movies", TorrentPrivacyType.Private);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client,
        [
            CreateTorrent("public-hash", isPrivate: false),
            CreateTorrent("private-hash", isPrivate: true),
        ]);

        DeletedHashes(client).ShouldBe(["public-hash", "private-hash"], ignoreOrder: true);
    }

    [Fact]
    public async Task SkipsTorrent_WhenMinimumSeedersNotReached()
    {
        AddRule("movies", minSeeders: 5);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(seederCount: 4)]);

        DeletedHashes(client).ShouldBeEmpty();
    }

    [Fact]
    public async Task CleansTorrent_WhenMinimumSeedersReached()
    {
        AddRule("movies", minSeeders: 5);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(seederCount: 5)]);

        DeletedHashes(client).ShouldBe(["hash1"]);
    }

    [Fact]
    public async Task SkipsTorrent_WhenMinimumSeedersConfiguredAndSeederCountUnavailable()
    {
        AddRule("movies", minSeeders: 5);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(seederCount: null)]);

        DeletedHashes(client).ShouldBeEmpty();
    }

    [Fact]
    public async Task CleansTorrent_WhenMinSeedersIsDisabled_AndSeederCountUnavailable()
    {
        AddRule("movies");
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(seederCount: null)]);

        DeletedHashes(client).ShouldBe(["hash1"]);
    }

    [Fact]
    public async Task SkipsTorrent_WhenStillActiveWithinInactiveWindow()
    {
        AddRule("movies", maxInactiveDays: 30);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(lastActivity: DateTime.UtcNow.AddDays(-5))]);

        DeletedHashes(client).ShouldBeEmpty();
    }

    [Fact]
    public async Task CleansTorrent_WhenInactiveLongerThanWindow()
    {
        AddRule("movies", maxInactiveDays: 30);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(lastActivity: DateTime.UtcNow.AddDays(-40))]);

        DeletedHashes(client).ShouldBe(["hash1"]);
    }

    [Fact]
    public async Task SkipsTorrent_WhenMaxInactiveDaysConfigured_AndLastActivityUnavailable()
    {
        AddRule("movies", maxInactiveDays: 30);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(lastActivity: null)]);

        DeletedHashes(client).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task SkipsTorrent_WhenMaxInactiveDaysConfigured_AndLastActivityIsUnixEpoch(int epochOffsetSeconds)
    {
        AddRule("movies", maxInactiveDays: 30);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(lastActivity: DateTime.UnixEpoch.AddSeconds(epochOffsetSeconds))]);

        DeletedHashes(client).ShouldBeEmpty();
    }

    [Fact]
    public async Task CleansTorrent_WhenMaxInactiveDaysDisabled_RegardlessOfActivity()
    {
        AddRule("movies");
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(lastActivity: DateTime.UtcNow)]);

        DeletedHashes(client).ShouldBe(["hash1"]);
    }

    [Fact]
    public async Task SkipsTorrent_WhenRatioAndSeedTimeLimitsDisabled()
    {
        AddRule("movies", maxRatio: -1, maxSeedTime: -1);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent()]);

        DeletedHashes(client).ShouldBeEmpty();
        await _eventPublisher.DidNotReceiveWithAnyArgs().PublishDownloadCleaned(default, default, default!, default);
    }

    [Fact]
    public async Task SkipsTorrent_WhenMinSeedTimeNotReached()
    {
        AddRule("movies", maxRatio: 0, minSeedTime: 24);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(seedingHours: 10)]);

        DeletedHashes(client).ShouldBeEmpty();
        _logger.HasLogContaining(LogLevel.Debug, "has not reached MIN_SEED_TIME").ShouldBeTrue();
    }

    [Fact]
    public async Task SkipsTorrent_WhenMaxRatioNotReached()
    {
        AddRule("movies", maxRatio: 5);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(ratio: 2.0)]);

        DeletedHashes(client).ShouldBeEmpty();
        _logger.HasLogContaining(LogLevel.Debug, "has not reached MAX_RATIO").ShouldBeTrue();
    }

    [Theory]
    [InlineData(5)]
    [InlineData(0)]
    public async Task DeletesTorrent_WhenMaxSeedTimeReached(double maxSeedTime)
    {
        AddRule("movies", maxRatio: -1, maxSeedTime: maxSeedTime);
        IPlainSeedingClient client = CreateClient();
        ITorrentItemWrapper torrent = CreateTorrent(seedingHours: 10);

        await CleanAsync(client, [torrent]);

        await client.Received(1).DeleteDownload(torrent, false);
        await _eventPublisher.Received(1).PublishDownloadCleaned(
            2.0, TimeSpan.FromHours(10), "movies", CleanReason.MaxSeedTimeReached);
        _logger.HasLogContaining(LogLevel.Information, "MAX_SEED_TIME").ShouldBeTrue();
    }

    [Fact]
    public async Task SkipsTorrent_WhenMaxSeedTimeNotReached()
    {
        AddRule("movies", maxRatio: -1, maxSeedTime: 24);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(seedingHours: 10)]);

        DeletedHashes(client).ShouldBeEmpty();
        _logger.HasLogContaining(LogLevel.Debug, "has not reached MAX_SEED_TIME").ShouldBeTrue();
    }

    [Fact]
    public async Task StopRule_PublishesStopped_WithMaxSeedTimeReason()
    {
        AddRule("movies", action: SeedingRuleAction.Stop, maxRatio: -1, maxSeedTime: 5);
        IPlainSeedingClient client = CreateClient();
        ITorrentItemWrapper torrent = CreateTorrent(seedingHours: 10);

        await CleanAsync(client, [torrent]);

        await client.Received(1).StopDownload(torrent);
        await _eventPublisher.Received(1).PublishDownloadStopped(
            2.0, TimeSpan.FromHours(10), "movies", CleanReason.MaxSeedTimeReached);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public async Task SkipsTorrent_WhenRatioIsNotFinite(double ratio)
    {
        AddRule("movies", maxRatio: 5);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(ratio: ratio)]);

        DeletedHashes(client).ShouldBeEmpty();
    }

    [Fact]
    public async Task SkipsTorrent_WhenMaxSeedTimeIsInfinite()
    {
        AddRule("movies", maxRatio: -1, maxSeedTime: double.PositiveInfinity);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent()]);

        DeletedHashes(client).ShouldBeEmpty();
        _logger.HasLogContaining(LogLevel.Error, "Failed to clean downloads for").ShouldBeFalse();
    }

    [Fact]
    public async Task SkipsTorrent_WhenMinSeedTimeIsInfinite()
    {
        AddRule("movies", maxRatio: 0, minSeedTime: double.PositiveInfinity);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent()]);

        DeletedHashes(client).ShouldBeEmpty();
        _logger.HasLogContaining(LogLevel.Error, "Failed to clean downloads for").ShouldBeFalse();
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public async Task PublishesZeroRatio_WhenDeletedRatioIsNotFinite(double ratio)
    {
        AddRule("movies", maxRatio: -1, maxSeedTime: 0);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(ratio: ratio)]);

        await _eventPublisher.Received(1).PublishDownloadCleaned(
            0.0, TimeSpan.FromHours(10), "movies", CleanReason.MaxSeedTimeReached);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public async Task PublishesZeroRatio_WhenStoppedRatioIsNotFinite(double ratio)
    {
        AddRule("movies", action: SeedingRuleAction.Stop, maxRatio: -1, maxSeedTime: 0);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(ratio: ratio)]);

        await _eventPublisher.Received(1).PublishDownloadStopped(
            0.0, TimeSpan.FromHours(10), "movies", CleanReason.MaxSeedTimeReached);
    }

    [Theory]
    [InlineData(DownloadClientTypeName.Deluge)]
    [InlineData(DownloadClientTypeName.Transmission)]
    [InlineData(DownloadClientTypeName.uTorrent)]
    [InlineData(DownloadClientTypeName.rTorrent)]
    [InlineData(DownloadClientTypeName.Amule)]
    public async Task LoadsTheRulesOfTheClientType(DownloadClientTypeName typeName)
    {
        _clientConfig.TypeName = typeName;
        ISeedingRule rule = typeName switch
        {
            DownloadClientTypeName.Deluge => new DelugeSeedingRule(),
            DownloadClientTypeName.Transmission => new TransmissionSeedingRule(),
            DownloadClientTypeName.uTorrent => new UTorrentSeedingRule(),
            DownloadClientTypeName.rTorrent => new RTorrentSeedingRule(),
            DownloadClientTypeName.Amule => new AmuleSeedingRule(),
            _ => throw new ArgumentOutOfRangeException(nameof(typeName)),
        };
        rule.Name = "movies";
        rule.Categories = ["movies"];
        rule.PrivacyType = TorrentPrivacyType.Both;
        rule.MaxRatio = 0;
        rule.Action = SeedingRuleAction.Delete;
        rule.DownloadClientConfigId = _clientConfig.Id;
        _dataContext.Add(rule);
        _dataContext.SaveChanges();
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent()]);

        DeletedHashes(client).ShouldBe(["hash1"]);
    }

    [Fact]
    public async Task ClientTypeWithoutSeedingRules_DoesNothing()
    {
        AddRule("movies");
        _clientConfig.TypeName = DownloadClientTypeName.Sabnzbd;
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent()]);

        DeletedHashes(client).ShouldBeEmpty();
        _logger.HasLogContaining(LogLevel.Debug, "No seeding rules found for").ShouldBeTrue();
    }

    [Fact]
    public async Task RatioWins_WhenBothRatioAndSeedTimeReached()
    {
        AddRule("movies", maxRatio: 1, maxSeedTime: 5);
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(ratio: 2.0, seedingHours: 10)]);

        await _eventPublisher.Received(1).PublishDownloadCleaned(
            2.0, TimeSpan.FromHours(10), "movies", CleanReason.MaxRatioReached);
    }

    [Fact]
    public async Task RecheckToggleOff_CleansMarkedTorrent_WithoutScanning()
    {
        AddRule("unlinked");
        AddUnlinkedConfig(recheckHardLinksBeforeCleanup: false);
        IUnlinkedSeedingClient client = CreateUnlinkedClient();
        ITorrentItemWrapper torrent = CreateTorrent(category: "unlinked");

        await CleanAsync(client, [torrent]);

        await client.Received(1).DeleteDownload(torrent, false);
        await _hardLinkScanner.DidNotReceiveWithAnyArgs().ScanForHardLinksAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task RecheckToggleOn_WhenUnlinkedDisabled_CleansWithoutScanning()
    {
        AddRule("unlinked");
        AddUnlinkedConfig(enabled: false);
        IUnlinkedSeedingClient client = CreateUnlinkedClient();
        ITorrentItemWrapper torrent = CreateTorrent(category: "unlinked");

        await CleanAsync(client, [torrent]);

        await client.Received(1).DeleteDownload(torrent, false);
        await _hardLinkScanner.DidNotReceiveWithAnyArgs().ScanForHardLinksAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task RecheckToggleOn_SkipsCategoryMarkedTorrent_WhenHardlinksAreBack()
    {
        AddRule("unlinked");
        AddUnlinkedConfig();
        ScannerReturns(hasHardlinks: true, hasErrors: false);
        IUnlinkedSeedingClient client = CreateUnlinkedClient();

        await CleanAsync(client, [CreateTorrent(category: "unlinked")]);

        await client.DidNotReceive().DeleteDownload(Arg.Any<IDownloadItem>(), Arg.Any<bool>());
        await client.DidNotReceive().StopDownload(Arg.Any<IDownloadItem>());
        await _eventPublisher.DidNotReceiveWithAnyArgs().PublishDownloadCleaned(default, default, default!, default);
        _logger.HasLogContaining(LogLevel.Information, "skip | download has hardlinks again").ShouldBeTrue();
    }

    [Fact]
    public async Task RecheckToggleOn_SkipsTagMarkedTorrent_WhenHardlinksAreBack()
    {
        AddRule("movies");
        AddUnlinkedConfig();
        ScannerReturns(hasHardlinks: true, hasErrors: false);
        IUnlinkedSeedingClient client = CreateUnlinkedClient();

        await CleanAsync(client, [CreateTorrent(category: "movies", tags: ["Unlinked"])]);

        await client.DidNotReceive().DeleteDownload(Arg.Any<IDownloadItem>(), Arg.Any<bool>());
        await _hardLinkScanner.ReceivedWithAnyArgs(1).ScanForHardLinksAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task RecheckToggleOn_SkipsMarkedTorrent_AndWarns_WhenScanFails()
    {
        AddRule("unlinked");
        AddUnlinkedConfig();
        ScannerReturns(hasHardlinks: false, hasErrors: true);
        IUnlinkedSeedingClient client = CreateUnlinkedClient();

        await CleanAsync(client, [CreateTorrent(category: "unlinked")]);

        await client.DidNotReceive().DeleteDownload(Arg.Any<IDownloadItem>(), Arg.Any<bool>());
        _logger.HasLogContaining(LogLevel.Warning, "skip | hardlinks could not be checked").ShouldBeTrue();
    }

    [Fact]
    public async Task RecheckToggleOn_CleansMarkedTorrent_WhenStillUnlinked()
    {
        AddRule("unlinked");
        AddUnlinkedConfig();
        ScannerReturns(hasHardlinks: false, hasErrors: false);
        IUnlinkedSeedingClient client = CreateUnlinkedClient();
        ITorrentItemWrapper torrent = CreateTorrent(category: "unlinked");

        await CleanAsync(client, [torrent]);

        await client.Received(1).DeleteDownload(torrent, false);
        await _eventPublisher.Received(1).PublishDownloadCleaned(
            2.0, TimeSpan.FromHours(10), "unlinked", CleanReason.MaxRatioReached);
    }

    [Fact]
    public async Task RecheckToggleOn_CleansUnmarkedTorrent_WithoutScanning()
    {
        AddRule("movies");
        AddUnlinkedConfig();
        IUnlinkedSeedingClient client = CreateUnlinkedClient();
        ITorrentItemWrapper torrent = CreateTorrent(category: "movies");

        await CleanAsync(client, [torrent]);

        await client.Received(1).DeleteDownload(torrent, false);
        await _hardLinkScanner.DidNotReceiveWithAnyArgs().ScanForHardLinksAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task RecheckToggleOn_ClientWithoutUnlinkedSupport_CleansWithoutScanning()
    {
        AddRule("unlinked");
        AddUnlinkedConfig();
        IPlainSeedingClient client = CreateClient();

        await CleanAsync(client, [CreateTorrent(category: "unlinked")]);

        DeletedHashes(client).ShouldBe(["hash1"]);
        await _hardLinkScanner.DidNotReceiveWithAnyArgs().ScanForHardLinksAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task RecheckToggleOn_WithIgnoredRootDirs_PopulatesFileCountsOnce_AndScansWithIgnoreRootDirs()
    {
        AddRule("unlinked");
        AddUnlinkedConfig(ignoredRootDirs: ["/data/media"]);
        ScannerReturns(hasHardlinks: false, hasErrors: false);
        IUnlinkedSeedingClient client = CreateUnlinkedClient();

        await CleanAsync(client,
        [
            CreateTorrent("hash1", "unlinked"),
            CreateTorrent("hash2", "unlinked"),
            CreateTorrent("hash3", "unlinked"),
        ]);

        _hardLinkFileService.Received(1).PopulateFileCounts(Arg.Is<IEnumerable<string>>(dirs => dirs.SequenceEqual(new[] { "/data/media" })));
        await _hardLinkScanner.Received(3).ScanForHardLinksAsync(
            Arg.Any<IUnlinkedCapable>(), Arg.Any<ITorrentItemWrapper>(), true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RecheckToggleOn_SkipsMarkedTorrent_AndCleansUnmarked_WhenPopulatingFileCountsFails()
    {
        AddRule("unlinked");
        AddRule("movies");
        AddUnlinkedConfig(ignoredRootDirs: ["/data/media"]);
        _hardLinkFileService
            .When(service => service.PopulateFileCounts(Arg.Any<IEnumerable<string>>()))
            .Do(_ => throw new IOException("unreadable"));
        IUnlinkedSeedingClient client = CreateUnlinkedClient();
        ITorrentItemWrapper marked = CreateTorrent("hash1", "unlinked");
        ITorrentItemWrapper unmarked = CreateTorrent("hash2", "movies");

        await CleanAsync(client, [marked, unmarked]);

        await client.DidNotReceive().DeleteDownload(marked, Arg.Any<bool>());
        await client.Received(1).DeleteDownload(unmarked, false);
        await _hardLinkScanner.DidNotReceiveWithAnyArgs().ScanForHardLinksAsync(default!, default!, default!, default);
        _logger.HasLogContaining(LogLevel.Warning, "skip | hardlinks could not be checked").ShouldBeTrue();
    }

    [Fact]
    public async Task RecheckToggleOn_WithIgnoredRootDirs_DoesNotPopulateFileCounts_WhenNoMarkedTorrent()
    {
        AddRule("movies");
        AddUnlinkedConfig(ignoredRootDirs: ["/data/media"]);
        IUnlinkedSeedingClient client = CreateUnlinkedClient();

        await CleanAsync(client, [CreateTorrent(category: "movies")]);

        _hardLinkFileService.DidNotReceiveWithAnyArgs().PopulateFileCounts(default(IEnumerable<string>)!);
    }

    [Fact]
    public async Task RecheckToggleOn_WithoutIgnoredRootDirs_DoesNotPopulateFileCounts()
    {
        AddRule("unlinked");
        AddUnlinkedConfig();
        ScannerReturns(hasHardlinks: false, hasErrors: false);
        IUnlinkedSeedingClient client = CreateUnlinkedClient();

        await CleanAsync(client, [CreateTorrent(category: "unlinked")]);

        _hardLinkFileService.DidNotReceiveWithAnyArgs().PopulateFileCounts(default(IEnumerable<string>)!);
        await _hardLinkScanner.Received(1).ScanForHardLinksAsync(
            Arg.Any<IUnlinkedCapable>(), Arg.Any<ITorrentItemWrapper>(), false, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RecheckToggleOn_StopRule_DoesNotStopMarkedTorrent_WhenHardlinksAreBack()
    {
        AddRule("unlinked", action: SeedingRuleAction.Stop);
        AddUnlinkedConfig();
        ScannerReturns(hasHardlinks: true, hasErrors: false);
        IUnlinkedSeedingClient client = CreateUnlinkedClient();

        await CleanAsync(client, [CreateTorrent(category: "unlinked")]);

        await client.DidNotReceive().StopDownload(Arg.Any<IDownloadItem>());
        await _eventPublisher.DidNotReceiveWithAnyArgs().PublishDownloadStopped(default, default, default!, default);
    }

    [Fact]
    public async Task RecheckScanHang_Stop_CancelsWithoutCleaning()
    {
        AddRule("unlinked");
        AddUnlinkedConfig();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<(bool HasHardlinks, bool HasErrors)> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _hardLinkScanner
            .ScanForHardLinksAsync(Arg.Any<IUnlinkedCapable>(), Arg.Any<ITorrentItemWrapper>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                started.SetResult();
                return pending.Task.WaitAsync(ci.ArgAt<CancellationToken>(3));
            });
        IUnlinkedSeedingClient client = CreateUnlinkedClient();
        ITorrentItemWrapper torrent = CreateTorrent(category: "unlinked");
        using CancellationTokenSource cts = new();

        Task clean = CleanAsync(client, [torrent], cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => clean.WaitAsync(TimeSpan.FromSeconds(30)));
        await client.DidNotReceive().DeleteDownload(torrent, Arg.Any<bool>());
        await client.DidNotReceive().StopDownload(torrent);
        await _eventPublisher.DidNotReceiveWithAnyArgs().PublishDownloadCleaned(default, default, default!, default);
    }
}
