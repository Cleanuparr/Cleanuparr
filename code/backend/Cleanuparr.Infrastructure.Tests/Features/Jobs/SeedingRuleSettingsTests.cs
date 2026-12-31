using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Events.Interfaces;
using Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.Files;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Infrastructure.Services;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs;

public sealed class SeedingRuleSettingsTests : IDisposable
{
    private readonly DataContext _dataContext;
    private readonly DownloadClientConfig _clientConfig;
    private readonly SeedingRuleEvaluator _evaluator = new();
    private readonly SeedingRulesCleanupService _sut;

    public SeedingRuleSettingsTests()
    {
        _dataContext = TestDataContextFactory.Create(seedData: false);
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

        IDryRunInterceptor dryRunInterceptor = Substitute.For<IDryRunInterceptor>();
        dryRunInterceptor
            .InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .Returns(call => call.ArgAt<Func<Task>>(0).Invoke());

        _sut = new SeedingRulesCleanupService(
            Substitute.For<ILogger<SeedingRulesCleanupService>>(),
            _evaluator,
            dryRunInterceptor,
            Substitute.For<IEventPublisher>(),
            TimeProvider.System,
            Substitute.For<IHardLinkScanner>(),
            Substitute.For<IHardLinkFileService>());
    }

    public void Dispose()
    {
        _dataContext.Dispose();
        GC.SuppressFinalize(this);
    }

    private static ISeedingRule CreateRule(DownloadClientTypeName typeName, Guid clientConfigId = default)
    {
        ISeedingRule rule = typeName switch
        {
            DownloadClientTypeName.qBittorrent => new QBitSeedingRule(),
            DownloadClientTypeName.Deluge => new DelugeSeedingRule(),
            DownloadClientTypeName.Transmission => new TransmissionSeedingRule(),
            DownloadClientTypeName.uTorrent => new UTorrentSeedingRule(),
            DownloadClientTypeName.rTorrent => new RTorrentSeedingRule(),
            DownloadClientTypeName.Amule => new AmuleSeedingRule(),
            _ => throw new ArgumentOutOfRangeException(nameof(typeName), typeName, null),
        };

        rule.Id = Guid.NewGuid();
        rule.DownloadClientConfigId = clientConfigId;
        rule.Name = "Rule";
        rule.Categories = ["movies"];
        rule.Priority = 1;
        rule.PrivacyType = TorrentPrivacyType.Both;
        rule.MaxRatio = 0;
        rule.MinSeedTime = 0;
        rule.MaxSeedTime = -1;
        rule.DeleteSourceFiles = false;
        rule.Action = SeedingRuleAction.Delete;
        return rule;
    }

    private ISeedingRule AddRule(DownloadClientTypeName typeName, Action<ISeedingRule>? configure = null)
    {
        _clientConfig.TypeName = typeName;
        _dataContext.SaveChanges();

        ISeedingRule rule = CreateRule(typeName, _clientConfig.Id);
        configure?.Invoke(rule);
        _dataContext.Add(rule);
        _dataContext.SaveChanges();
        return rule;
    }

    private static ITorrentItemWrapper CreateTorrent(
        string hash = "hash1",
        string category = "movies",
        bool isPrivate = false,
        IReadOnlyList<string>? trackerDomains = null,
        int? seederCount = null,
        double ratio = 0,
        double seedingHours = 0,
        bool isStopped = false)
    {
        ITorrentItemWrapper torrent = Substitute.For<ITorrentItemWrapper>();
        torrent.DownloadId.Returns(hash);
        torrent.Name.Returns($"Test {hash}");
        torrent.Category.Returns(category);
        torrent.IsPrivate.Returns(isPrivate);
        torrent.TrackerDomains.Returns(trackerDomains ?? Array.Empty<string>());
        torrent.Tags.Returns(Array.Empty<string>());
        torrent.SeederCount.Returns(seederCount);
        torrent.Ratio.Returns(ratio);
        torrent.SeedingTimeSeconds.Returns((long)TimeSpan.FromHours(seedingHours).TotalSeconds);
        torrent.LastActivityTime.Returns((DateTime?)null);
        torrent.IsStopped.Returns(isStopped);
        return torrent;
    }

    private ISeedingCleanupCapable CreateClient()
    {
        ISeedingCleanupCapable client = Substitute.For<ISeedingCleanupCapable>();
        client.ClientConfig.Returns(_clientConfig);
        return client;
    }

    private static string[] DeletedHashes(ISeedingCleanupCapable client) =>
        client.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IDownloadService.DeleteDownload))
            .Select(call => ((IDownloadItem)call.GetArguments()[0]!).DownloadId)
            .ToArray();

    [Theory]
    [InlineData(DownloadClientTypeName.qBittorrent)]
    [InlineData(DownloadClientTypeName.Deluge)]
    [InlineData(DownloadClientTypeName.Transmission)]
    [InlineData(DownloadClientTypeName.uTorrent)]
    [InlineData(DownloadClientTypeName.rTorrent)]
    [InlineData(DownloadClientTypeName.Amule)]
    public void Categories_MatchesOnlyListedCategories(DownloadClientTypeName typeName)
    {
        ISeedingRule rule = CreateRule(typeName);
        rule.Categories = ["movies"];

        _evaluator.GetMatchingRule(CreateTorrent(category: "movies"), [rule]).ShouldBe(rule);
        _evaluator.GetMatchingRule(CreateTorrent(category: "tv"), [rule]).ShouldBeNull();
    }

    [Theory]
    [InlineData(DownloadClientTypeName.qBittorrent)]
    [InlineData(DownloadClientTypeName.Deluge)]
    [InlineData(DownloadClientTypeName.Transmission)]
    [InlineData(DownloadClientTypeName.uTorrent)]
    [InlineData(DownloadClientTypeName.rTorrent)]
    [InlineData(DownloadClientTypeName.Amule)]
    public void TrackerPatterns_MatchTrackerSuffix(DownloadClientTypeName typeName)
    {
        ISeedingRule rule = CreateRule(typeName);
        rule.TrackerPatterns = ["example.com"];

        _evaluator.GetMatchingRule(CreateTorrent(trackerDomains: ["tracker.example.com"]), [rule]).ShouldBe(rule);
        _evaluator.GetMatchingRule(CreateTorrent(trackerDomains: ["tracker.other.org"]), [rule]).ShouldBeNull();
    }

    [Theory]
    [InlineData(DownloadClientTypeName.qBittorrent)]
    [InlineData(DownloadClientTypeName.Deluge)]
    [InlineData(DownloadClientTypeName.Transmission)]
    [InlineData(DownloadClientTypeName.uTorrent)]
    [InlineData(DownloadClientTypeName.rTorrent)]
    [InlineData(DownloadClientTypeName.Amule)]
    public void PrivacyType_MatchesTorrentPrivacy(DownloadClientTypeName typeName)
    {
        ISeedingRule publicRule = CreateRule(typeName);
        publicRule.PrivacyType = TorrentPrivacyType.Public;
        ISeedingRule privateRule = CreateRule(typeName);
        privateRule.PrivacyType = TorrentPrivacyType.Private;
        ISeedingRule bothRule = CreateRule(typeName);
        bothRule.PrivacyType = TorrentPrivacyType.Both;

        _evaluator.GetMatchingRule(CreateTorrent(isPrivate: false), [publicRule]).ShouldBe(publicRule);
        _evaluator.GetMatchingRule(CreateTorrent(isPrivate: true), [publicRule]).ShouldBeNull();
        _evaluator.GetMatchingRule(CreateTorrent(isPrivate: true), [privateRule]).ShouldBe(privateRule);
        _evaluator.GetMatchingRule(CreateTorrent(isPrivate: false), [privateRule]).ShouldBeNull();
        _evaluator.GetMatchingRule(CreateTorrent(isPrivate: false), [bothRule]).ShouldBe(bothRule);
        _evaluator.GetMatchingRule(CreateTorrent(isPrivate: true), [bothRule]).ShouldBe(bothRule);
    }

    [Theory]
    [InlineData(DownloadClientTypeName.qBittorrent)]
    [InlineData(DownloadClientTypeName.Deluge)]
    [InlineData(DownloadClientTypeName.Transmission)]
    [InlineData(DownloadClientTypeName.uTorrent)]
    [InlineData(DownloadClientTypeName.rTorrent)]
    [InlineData(DownloadClientTypeName.Amule)]
    public void PriorityOrder_PicksLowestPriorityNumber(DownloadClientTypeName typeName)
    {
        ISeedingRule lowerPriority = CreateRule(typeName);
        lowerPriority.Priority = 5;
        ISeedingRule higherPriority = CreateRule(typeName);
        higherPriority.Priority = 1;

        _evaluator.GetMatchingRule(CreateTorrent(), [lowerPriority, higherPriority]).ShouldBe(higherPriority);
    }

    [Theory]
    [InlineData(DownloadClientTypeName.qBittorrent)]
    [InlineData(DownloadClientTypeName.Deluge)]
    [InlineData(DownloadClientTypeName.Transmission)]
    [InlineData(DownloadClientTypeName.uTorrent)]
    [InlineData(DownloadClientTypeName.rTorrent)]
    [InlineData(DownloadClientTypeName.Amule)]
    public async Task MinSeedTime_BlocksRatioCleaningUntilReached(DownloadClientTypeName typeName)
    {
        AddRule(typeName, rule =>
        {
            rule.MaxRatio = 1;
            rule.MinSeedTime = 24;
        });
        ISeedingCleanupCapable client = CreateClient();
        ITorrentItemWrapper tooEarly = CreateTorrent(hash: "early", ratio: 2, seedingHours: 10);
        ITorrentItemWrapper ready = CreateTorrent(hash: "ready", ratio: 2, seedingHours: 25);

        await _sut.CleanAsync(client, [tooEarly, ready], await _dataContext.LoadSettingsAsync(client));

        DeletedHashes(client).ShouldBe(["ready"]);
    }

    [Theory]
    [InlineData(DownloadClientTypeName.qBittorrent)]
    [InlineData(DownloadClientTypeName.Deluge)]
    [InlineData(DownloadClientTypeName.Transmission)]
    [InlineData(DownloadClientTypeName.uTorrent)]
    [InlineData(DownloadClientTypeName.rTorrent)]
    [InlineData(DownloadClientTypeName.Amule)]
    public async Task MaxSeedTime_CleansOnlyAfterReached(DownloadClientTypeName typeName)
    {
        AddRule(typeName, rule =>
        {
            rule.MaxRatio = -1;
            rule.MaxSeedTime = 24;
        });
        ISeedingCleanupCapable client = CreateClient();
        ITorrentItemWrapper tooEarly = CreateTorrent(hash: "early", seedingHours: 10);
        ITorrentItemWrapper ready = CreateTorrent(hash: "ready", seedingHours: 25);

        await _sut.CleanAsync(client, [tooEarly, ready], await _dataContext.LoadSettingsAsync(client));

        DeletedHashes(client).ShouldBe(["ready"]);
    }

    [Theory]
    [InlineData(DownloadClientTypeName.qBittorrent)]
    [InlineData(DownloadClientTypeName.Deluge)]
    [InlineData(DownloadClientTypeName.Transmission)]
    [InlineData(DownloadClientTypeName.uTorrent)]
    [InlineData(DownloadClientTypeName.rTorrent)]
    [InlineData(DownloadClientTypeName.Amule)]
    public async Task MaxRatio_CleansOnlyAfterReached(DownloadClientTypeName typeName)
    {
        AddRule(typeName, rule =>
        {
            rule.MaxRatio = 2;
            rule.MaxSeedTime = -1;
        });
        ISeedingCleanupCapable client = CreateClient();
        ITorrentItemWrapper below = CreateTorrent(hash: "below", ratio: 1);
        ITorrentItemWrapper reached = CreateTorrent(hash: "reached", ratio: 2.5);

        await _sut.CleanAsync(client, [below, reached], await _dataContext.LoadSettingsAsync(client));

        DeletedHashes(client).ShouldBe(["reached"]);
    }

    [Theory]
    [InlineData(DownloadClientTypeName.qBittorrent)]
    [InlineData(DownloadClientTypeName.Deluge)]
    [InlineData(DownloadClientTypeName.Transmission)]
    [InlineData(DownloadClientTypeName.uTorrent)]
    public async Task MinSeeders_CleansOnlyWhenReached(DownloadClientTypeName typeName)
    {
        AddRule(typeName, rule => ((ISeedersFilterable)rule).MinSeeders = 5);
        ISeedingCleanupCapable client = CreateClient();
        ITorrentItemWrapper tooFew = CreateTorrent(hash: "few", seederCount: 4);
        ITorrentItemWrapper enough = CreateTorrent(hash: "enough", seederCount: 5);

        await _sut.CleanAsync(client, [tooFew, enough], await _dataContext.LoadSettingsAsync(client));

        DeletedHashes(client).ShouldBe(["enough"]);
    }

    [Theory]
    [InlineData(DownloadClientTypeName.qBittorrent, false)]
    [InlineData(DownloadClientTypeName.qBittorrent, true)]
    [InlineData(DownloadClientTypeName.Deluge, false)]
    [InlineData(DownloadClientTypeName.Deluge, true)]
    [InlineData(DownloadClientTypeName.Transmission, false)]
    [InlineData(DownloadClientTypeName.Transmission, true)]
    [InlineData(DownloadClientTypeName.uTorrent, false)]
    [InlineData(DownloadClientTypeName.uTorrent, true)]
    [InlineData(DownloadClientTypeName.rTorrent, false)]
    [InlineData(DownloadClientTypeName.rTorrent, true)]
    [InlineData(DownloadClientTypeName.Amule, false)]
    [InlineData(DownloadClientTypeName.Amule, true)]
    public async Task DeleteSourceFiles_IsPassedToTheClient(DownloadClientTypeName typeName, bool deleteSourceFiles)
    {
        AddRule(typeName, rule => rule.DeleteSourceFiles = deleteSourceFiles);
        ISeedingCleanupCapable client = CreateClient();
        ITorrentItemWrapper torrent = CreateTorrent();

        await _sut.CleanAsync(client, [torrent], await _dataContext.LoadSettingsAsync(client));

        await client.Received(1).DeleteDownload(torrent, deleteSourceFiles);
    }

    [Theory]
    [InlineData(DownloadClientTypeName.qBittorrent)]
    [InlineData(DownloadClientTypeName.Deluge)]
    [InlineData(DownloadClientTypeName.Transmission)]
    [InlineData(DownloadClientTypeName.uTorrent)]
    [InlineData(DownloadClientTypeName.rTorrent)]
    [InlineData(DownloadClientTypeName.Amule)]
    public async Task StopAction_StopsTheDownloadInsteadOfDeleting(DownloadClientTypeName typeName)
    {
        AddRule(typeName, rule => rule.Action = SeedingRuleAction.Stop);
        ISeedingCleanupCapable client = CreateClient();
        ITorrentItemWrapper torrent = CreateTorrent();

        await _sut.CleanAsync(client, [torrent], await _dataContext.LoadSettingsAsync(client));

        await client.Received(1).StopDownload(torrent);
        await client.DidNotReceive().DeleteDownload(Arg.Any<IDownloadItem>(), Arg.Any<bool>());
    }
}
