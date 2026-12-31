using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Events.Interfaces;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.ItemStriker;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Cleanuparr.Persistence.Models.State;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs;

public sealed class DeadTorrentServiceTests : IDisposable
{
    private readonly DataContext _dataContext;
    private readonly IStriker _striker;
    private readonly IDeadTorrentCapable _downloadService;
    private readonly ICategoryChangeService _categoryChangeService;
    private readonly DownloadClientConfig _clientConfig;
    private readonly FakeTimeProvider _timeProvider;
    private readonly ILogger<DeadTorrentService> _logger;
    private readonly DeadTorrentService _sut;

    public DeadTorrentServiceTests()
    {
        _dataContext = TestDataContextFactory.Create(seedData: false);
        _striker = Substitute.For<IStriker>();
        _downloadService = Substitute.For<IDeadTorrentCapable>();
        _categoryChangeService = Substitute.For<ICategoryChangeService>();
        _timeProvider = new FakeTimeProvider();

        _clientConfig = new DownloadClientConfig
        {
            Id = Guid.NewGuid(),
            Name = "Test qBittorrent",
            TypeName = DownloadClientTypeName.qBittorrent,
            Type = DownloadClientType.Torrent,
            Enabled = true,
            Host = new Uri("http://localhost:8080"),
        };
        _downloadService.ClientConfig.Returns(_clientConfig);

        _dataContext.DownloadClients.Add(_clientConfig);
        _dataContext.SaveChanges();

        _logger = Substitute.For<ILogger<DeadTorrentService>>();
        _sut = new DeadTorrentService(_logger, _timeProvider, _striker, _categoryChangeService);
    }

    private async Task ProcessAsync(IDeadTorrentCapable downloadService, List<ITorrentItemWrapper> downloads)
    {
        DownloadCleanerClientSettingsSnapshot settings = await _dataContext.LoadSettingsAsync(downloadService);
        await _sut.ProcessAsync(downloadService, downloads, settings);
    }

    public void Dispose()
    {
        _dataContext.Dispose();
        GC.SuppressFinalize(this);
    }

    private void AddConfig(bool enabled = true, ushort maxStrikes = 3, bool useTag = false, List<string>? categories = null, bool ignoreSeeders = false, string targetCategory = "cleanuparr-dead")
    {
        _dataContext.DeadTorrentConfigs.Add(new DeadTorrentConfig
        {
            DownloadClientConfigId = _clientConfig.Id,
            Enabled = enabled,
            TargetCategory = targetCategory,
            UseTag = useTag,
            MaxStrikes = maxStrikes,
            Categories = categories ?? ["movies"],
            IgnoreSeeders = ignoreSeeders,
        });
        _dataContext.SaveChanges();
    }

    private IIgnoreSeedersCapable CreateIgnoreSeedersService()
    {
        IIgnoreSeedersCapable service = Substitute.For<IIgnoreSeedersCapable>();
        service.ClientConfig.Returns(_clientConfig);
        return service;
    }

    private static ITorrentItemWrapper CreateTorrent(
        string hash,
        string category,
        int? seederCount,
        string[]? tags = null,
        TrackerHealth health = TrackerHealth.Unsupported,
        DateTimeOffset? addedOn = null)
    {
        var torrent = Substitute.For<ITorrentItemWrapper>();
        torrent.DownloadId.Returns(hash);
        torrent.Name.Returns($"Test {hash}");
        torrent.Category.Returns(category);
        torrent.SeederCount.Returns(seederCount);
        torrent.Tags.Returns(tags ?? Array.Empty<string>());
        torrent.TrackerHealth.Returns(health);
        torrent.AddedOn.Returns(addedOn);
        return torrent;
    }

    [Fact]
    public async Task NoConfig_DoesNothing()
    {
        var downloads = new List<ITorrentItemWrapper> { CreateTorrent("hash1", "movies", 0) };

        await ProcessAsync(_downloadService, downloads);

        await _striker.DidNotReceiveWithAnyArgs().StrikeAndCheckLimit(default!, default!, default, default);
        await _categoryChangeService.DidNotReceiveWithAnyArgs().ChangeCategoryAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task Disabled_DoesNothing()
    {
        AddConfig(enabled: false);
        var downloads = new List<ITorrentItemWrapper> { CreateTorrent("hash1", "movies", 0) };

        await ProcessAsync(_downloadService, downloads);

        await _striker.DidNotReceiveWithAnyArgs().StrikeAndCheckLimit(default!, default!, default, default);
    }

    [Fact]
    public async Task ZeroSeeders_BelowThreshold_StrikesButDoesNotMove()
    {
        AddConfig();
        _striker.StrikeAndCheckLimit(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ushort>(), StrikeType.DeadTorrent)
            .Returns(false);
        var downloads = new List<ITorrentItemWrapper> { CreateTorrent("hash1", "movies", 0) };

        await ProcessAsync(_downloadService, downloads);

        await _striker.Received(1).StrikeAndCheckLimit("hash1", Arg.Any<string>(), (ushort)3, StrikeType.DeadTorrent);
        await _categoryChangeService.DidNotReceiveWithAnyArgs().ChangeCategoryAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task ZeroSeeders_AtThreshold_MovesToCategory()
    {
        AddConfig();
        _striker.StrikeAndCheckLimit(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ushort>(), StrikeType.DeadTorrent)
            .Returns(true);
        var torrent = CreateTorrent("hash1", "movies", 0);
        var downloads = new List<ITorrentItemWrapper> { torrent };

        await ProcessAsync(_downloadService, downloads);

        await _categoryChangeService.Received(1).ChangeCategoryAsync(_downloadService, torrent, "cleanuparr-dead", false);
    }

    [Fact]
    public async Task ChangeCategoryThrowsNotFound_SkipsTorrent_AndMovesNext()
    {
        AddConfig();
        _striker.StrikeAndCheckLimit(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ushort>(), StrikeType.DeadTorrent)
            .Returns(true);
        ITorrentItemWrapper vanished = CreateTorrent("hash1", "movies", 0);
        ITorrentItemWrapper next = CreateTorrent("hash2", "movies", 0);
        _downloadService
            .ChangeCategoryInClientAsync(vanished, Arg.Any<string>(), Arg.Any<bool>())
            .ThrowsAsync(new DownloadNotFoundException("hash1"));
        IEventPublisher eventPublisher = Substitute.For<IEventPublisher>();
        DeadTorrentService sut = new(_logger, _timeProvider, _striker, new CategoryChangeService(new PassThroughDryRunInterceptor(), eventPublisher));

        await sut.ProcessAsync(_downloadService, [vanished, next], await _dataContext.LoadSettingsAsync(_downloadService));

        await _downloadService.Received(1).ChangeCategoryInClientAsync(next, "cleanuparr-dead", false);
        await eventPublisher.Received(1).PublishCategoryChanged("movies", "cleanuparr-dead", false);
    }

    [Fact]
    public async Task MaxStrikesFour_MovesOnFourthRunAndNotBefore()
    {
        AddConfig(maxStrikes: 4);
        using EventsContext eventsContext = TestDataContextFactory.CreateEvents();
        Guid jobRunId = Guid.NewGuid();
        eventsContext.JobRuns.Add(new JobRun { Id = jobRunId, Type = JobType.QueueCleaner });
        eventsContext.SaveChanges();
        ContextProvider.SetJobRunId(jobRunId);

        IDryRunInterceptor dryRunInterceptor = Substitute.For<IDryRunInterceptor>();
        dryRunInterceptor.IsDryRunEnabled().Returns(false);
        IEventPublisher eventPublisher = Substitute.For<IEventPublisher>();
        eventPublisher
            .PublishStrike(Arg.Any<StrikeType>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid>())
            .Returns(Task.CompletedTask);
        Striker striker = new(Substitute.For<ILogger<Striker>>(), eventsContext, eventPublisher, dryRunInterceptor);
        DeadTorrentService sut = new(_logger, _timeProvider, striker, _categoryChangeService);
        ITorrentItemWrapper torrent = CreateTorrent("hash1", "movies", 0);

        for (int run = 0; run < 3; run++)
        {
            await sut.ProcessAsync(_downloadService, [torrent], await _dataContext.LoadSettingsAsync(_downloadService));
            await _categoryChangeService.DidNotReceiveWithAnyArgs().ChangeCategoryAsync(default!, default!, default!, default);
        }

        await sut.ProcessAsync(_downloadService, [torrent], await _dataContext.LoadSettingsAsync(_downloadService));

        await _categoryChangeService.Received(1).ChangeCategoryAsync(_downloadService, torrent, "cleanuparr-dead", false);
    }

    [Fact]
    public async Task CustomTargetCategory_IsCreatedAndPassedToTheClient()
    {
        AddConfig(targetCategory: "custom-dead");
        _striker.StrikeAndCheckLimit(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ushort>(), StrikeType.DeadTorrent)
            .Returns(true);
        ITorrentItemWrapper torrent = CreateTorrent("hash1", "movies", 0);

        await _sut.ProcessAsync(_downloadService, [torrent], await _dataContext.LoadSettingsAsync(_downloadService));

        await _downloadService.Received(1).CreateCategoryAsync("custom-dead");
        await _categoryChangeService.Received(1).ChangeCategoryAsync(_downloadService, torrent, "custom-dead", false);
    }

    [Fact]
    public async Task WithSeeders_ResetsStrikesAndDoesNotMove()
    {
        AddConfig();
        var downloads = new List<ITorrentItemWrapper> { CreateTorrent("hash1", "movies", 5) };

        await ProcessAsync(_downloadService, downloads);

        await _striker.Received(1).ResetStrikeAsync("hash1", Arg.Any<string>(), StrikeType.DeadTorrent);
        await _striker.DidNotReceiveWithAnyArgs().StrikeAndCheckLimit(default!, default!, default, default);
        await _categoryChangeService.DidNotReceiveWithAnyArgs().ChangeCategoryAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task UnavailableSeederCount_IsDead_Strikes()
    {
        AddConfig();
        _striker.StrikeAndCheckLimit(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ushort>(), StrikeType.DeadTorrent)
            .Returns(false);
        var downloads = new List<ITorrentItemWrapper> { CreateTorrent("hash1", "movies", null) };

        await ProcessAsync(_downloadService, downloads);

        await _striker.Received(1).StrikeAndCheckLimit("hash1", Arg.Any<string>(), (ushort)3, StrikeType.DeadTorrent);
        await _striker.DidNotReceiveWithAnyArgs().ResetStrikeAsync(default!, default!, default);
    }

    [Fact]
    public async Task NegativeSeederCount_IsDead_Strikes()
    {
        AddConfig();
        _striker.StrikeAndCheckLimit(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ushort>(), StrikeType.DeadTorrent)
            .Returns(false);
        var downloads = new List<ITorrentItemWrapper> { CreateTorrent("hash1", "movies", -1) };

        await ProcessAsync(_downloadService, downloads);

        await _striker.Received(1).StrikeAndCheckLimit("hash1", Arg.Any<string>(), (ushort)3, StrikeType.DeadTorrent);
        await _striker.DidNotReceiveWithAnyArgs().ResetStrikeAsync(default!, default!, default);
    }

    [Fact]
    public async Task SkipsTorrentsNotInConfiguredCategories()
    {
        AddConfig(categories: ["movies"]);
        var downloads = new List<ITorrentItemWrapper> { CreateTorrent("hash1", "tv", 0) };

        await ProcessAsync(_downloadService, downloads);

        await _striker.DidNotReceiveWithAnyArgs().StrikeAndCheckLimit(default!, default!, default, default);
    }

    [Fact]
    public async Task SkipsTorrentsAlreadyInTargetCategory()
    {
        AddConfig();
        var downloads = new List<ITorrentItemWrapper> { CreateTorrent("hash1", "cleanuparr-dead", 0) };

        await ProcessAsync(_downloadService, downloads);

        await _striker.DidNotReceiveWithAnyArgs().StrikeAndCheckLimit(default!, default!, default, default);
    }

    [Fact]
    public async Task SkipsTorrentsAlreadyTagged_WhenUseTag()
    {
        AddConfig(useTag: true);
        IDeadTorrentCapable taggingService = Substitute.For<IDeadTorrentCapable, ITaggingCapable>();
        taggingService.ClientConfig.Returns(_clientConfig);
        List<ITorrentItemWrapper> downloads = [CreateTorrent("hash1", "movies", 0, tags: ["cleanuparr-dead"])];

        await ProcessAsync(taggingService, downloads);

        await _striker.DidNotReceiveWithAnyArgs().StrikeAndCheckLimit(default!, default!, default, default);
        await _categoryChangeService.DidNotReceiveWithAnyArgs().ChangeCategoryAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task UseTag_WithoutTaggingSupport_SkipsTorrentsAlreadyInTargetCategory()
    {
        AddConfig(useTag: true, categories: ["movies", "cleanuparr-dead"]);
        List<ITorrentItemWrapper> downloads = [CreateTorrent("hash1", "cleanuparr-dead", 0)];

        await ProcessAsync(_downloadService, downloads);

        await _striker.DidNotReceiveWithAnyArgs().StrikeAndCheckLimit(default!, default!, default, default);
        await _categoryChangeService.DidNotReceiveWithAnyArgs().ChangeCategoryAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task UseTag_WhenCategoryChanged_LogsTagAsFalse()
    {
        AddConfig(useTag: true);
        _striker.StrikeAndCheckLimit(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ushort>(), StrikeType.DeadTorrent)
            .Returns(true);
        ITorrentItemWrapper torrent = CreateTorrent("hash1", "movies", 0);
        _categoryChangeService.ChangeCategoryAsync(_downloadService, torrent, "cleanuparr-dead", true).Returns(false);

        await ProcessAsync(_downloadService, [torrent], await _dataContext.LoadSettingsAsync(_downloadService));

        _logger.Received(1).Log(
            LogLevel.Information,
            Arg.Any<EventId>(),
            Arg.Is<object>(state => state.ToString()!.Contains("tag: False")),
            Arg.Any<Exception?>(),
            Arg.Any<Func<object, Exception?, string>>());
    }

    [Fact]
    public async Task Unregistered_WithPositiveSeederCount_Strikes()
    {
        AddConfig();
        _striker.StrikeAndCheckLimit(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ushort>(), StrikeType.DeadTorrent)
            .Returns(false);
        List<ITorrentItemWrapper> downloads = new List<ITorrentItemWrapper>
        {
            CreateTorrent("hash1", "movies", 2, health: TrackerHealth.Unregistered, addedOn: _timeProvider.GetUtcNow().AddDays(-30)),
        };

        await ProcessAsync(_downloadService, downloads);

        await _striker.Received(1).StrikeAndCheckLimit("hash1", Arg.Any<string>(), (ushort)3, StrikeType.DeadTorrent);
        await _striker.DidNotReceiveWithAnyArgs().ResetStrikeAsync(default!, default!, default);
    }

    [Fact]
    public async Task Unregistered_AtThreshold_MovesToCategory()
    {
        AddConfig();
        _striker.StrikeAndCheckLimit(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ushort>(), StrikeType.DeadTorrent)
            .Returns(true);
        ITorrentItemWrapper torrent = CreateTorrent("hash1", "movies", 2, health: TrackerHealth.Unregistered, addedOn: _timeProvider.GetUtcNow().AddDays(-30));
        List<ITorrentItemWrapper> downloads = new List<ITorrentItemWrapper> { torrent };

        await ProcessAsync(_downloadService, downloads);

        await _categoryChangeService.Received(1).ChangeCategoryAsync(_downloadService, torrent, "cleanuparr-dead", false);
    }

    [Fact]
    public async Task Unregistered_WithinGracePeriod_ResetsStrikes()
    {
        AddConfig();
        List<ITorrentItemWrapper> downloads = new List<ITorrentItemWrapper>
        {
            CreateTorrent("hash1", "movies", 2, health: TrackerHealth.Unregistered, addedOn: _timeProvider.GetUtcNow().AddMinutes(-10)),
        };

        await ProcessAsync(_downloadService, downloads);

        await _striker.Received(1).ResetStrikeAsync("hash1", Arg.Any<string>(), StrikeType.DeadTorrent);
        await _striker.DidNotReceiveWithAnyArgs().StrikeAndCheckLimit(default!, default!, default, default);
    }

    [Fact]
    public async Task Unregistered_WithFutureAddedOn_Strikes()
    {
        AddConfig();
        _striker.StrikeAndCheckLimit(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ushort>(), StrikeType.DeadTorrent)
            .Returns(false);
        List<ITorrentItemWrapper> downloads = new List<ITorrentItemWrapper>
        {
            CreateTorrent("hash1", "movies", 2, health: TrackerHealth.Unregistered, addedOn: _timeProvider.GetUtcNow().AddHours(5)),
        };

        await ProcessAsync(_downloadService, downloads);

        await _striker.Received(1).StrikeAndCheckLimit("hash1", Arg.Any<string>(), (ushort)3, StrikeType.DeadTorrent);
        await _striker.DidNotReceiveWithAnyArgs().ResetStrikeAsync(default!, default!, default);
    }

    [Fact]
    public async Task Unregistered_WithNullAddedOn_Strikes()
    {
        AddConfig();
        _striker.StrikeAndCheckLimit(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ushort>(), StrikeType.DeadTorrent)
            .Returns(false);
        List<ITorrentItemWrapper> downloads = new List<ITorrentItemWrapper>
        {
            CreateTorrent("hash1", "movies", 2, health: TrackerHealth.Unregistered),
        };

        await ProcessAsync(_downloadService, downloads);

        await _striker.Received(1).StrikeAndCheckLimit("hash1", Arg.Any<string>(), (ushort)3, StrikeType.DeadTorrent);
        await _striker.DidNotReceiveWithAnyArgs().ResetStrikeAsync(default!, default!, default);
    }

    [Fact]
    public async Task Inconclusive_WithSeeders_ResetsStrikes()
    {
        AddConfig();
        List<ITorrentItemWrapper> downloads = new List<ITorrentItemWrapper>
        {
            CreateTorrent("hash1", "movies", 2, health: TrackerHealth.Inconclusive, addedOn: _timeProvider.GetUtcNow().AddDays(-30)),
        };

        await ProcessAsync(_downloadService, downloads);

        await _striker.Received(1).ResetStrikeAsync("hash1", Arg.Any<string>(), StrikeType.DeadTorrent);
        await _striker.DidNotReceiveWithAnyArgs().StrikeAndCheckLimit(default!, default!, default, default);
    }

    [Fact]
    public async Task Working_WithSeeders_ResetsStrikes()
    {
        AddConfig();
        List<ITorrentItemWrapper> downloads = new List<ITorrentItemWrapper>
        {
            CreateTorrent("hash1", "movies", 2, health: TrackerHealth.Working, addedOn: _timeProvider.GetUtcNow().AddDays(-30)),
        };

        await ProcessAsync(_downloadService, downloads);

        await _striker.Received(1).ResetStrikeAsync("hash1", Arg.Any<string>(), StrikeType.DeadTorrent);
        await _striker.DidNotReceiveWithAnyArgs().StrikeAndCheckLimit(default!, default!, default, default);
    }

    [Fact]
    public async Task Unregistered_WithZeroSeeders_Strikes()
    {
        AddConfig();
        _striker.StrikeAndCheckLimit(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ushort>(), StrikeType.DeadTorrent)
            .Returns(false);
        List<ITorrentItemWrapper> downloads = new List<ITorrentItemWrapper>
        {
            CreateTorrent("hash1", "movies", 0, health: TrackerHealth.Unregistered, addedOn: _timeProvider.GetUtcNow().AddMinutes(-10)),
        };

        await ProcessAsync(_downloadService, downloads);

        await _striker.Received(1).StrikeAndCheckLimit("hash1", Arg.Any<string>(), (ushort)3, StrikeType.DeadTorrent);
        await _striker.DidNotReceiveWithAnyArgs().ResetStrikeAsync(default!, default!, default);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(null)]
    public async Task IgnoreSeeders_NoSeeders_WorkingTracker_ResetsStrikes(int? seeders)
    {
        AddConfig(ignoreSeeders: true);
        IIgnoreSeedersCapable service = CreateIgnoreSeedersService();
        List<ITorrentItemWrapper> downloads = new List<ITorrentItemWrapper>
        {
            CreateTorrent("hash1", "movies", seeders, health: TrackerHealth.Working),
        };

        await ProcessAsync(service, downloads);

        await _striker.Received(1).ResetStrikeAsync("hash1", Arg.Any<string>(), StrikeType.DeadTorrent);
        await _striker.DidNotReceiveWithAnyArgs().StrikeAndCheckLimit(default!, default!, default, default);
    }

    [Theory]
    [InlineData(TrackerHealth.Inconclusive)]
    [InlineData(TrackerHealth.Unsupported)]
    public async Task IgnoreSeeders_NoSeeders_NonWorkingTracker_HoldsStrikes(TrackerHealth health)
    {
        AddConfig(ignoreSeeders: true);
        IIgnoreSeedersCapable service = CreateIgnoreSeedersService();
        List<ITorrentItemWrapper> downloads = new List<ITorrentItemWrapper>
        {
            CreateTorrent("hash1", "movies", 0, health: health),
        };

        await ProcessAsync(service, downloads);

        await _striker.DidNotReceiveWithAnyArgs().ResetStrikeAsync(default!, default!, default);
        await _striker.DidNotReceiveWithAnyArgs().StrikeAndCheckLimit(default!, default!, default, default);
    }

    [Fact]
    public async Task IgnoreSeeders_Unregistered_Strikes()
    {
        AddConfig(ignoreSeeders: true);
        _striker.StrikeAndCheckLimit(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ushort>(), StrikeType.DeadTorrent)
            .Returns(false);
        IIgnoreSeedersCapable service = CreateIgnoreSeedersService();
        List<ITorrentItemWrapper> downloads = new List<ITorrentItemWrapper>
        {
            CreateTorrent("hash1", "movies", 5, health: TrackerHealth.Unregistered, addedOn: _timeProvider.GetUtcNow().AddDays(-30)),
        };

        await ProcessAsync(service, downloads);

        await _striker.Received(1).StrikeAndCheckLimit("hash1", Arg.Any<string>(), (ushort)3, StrikeType.DeadTorrent);
        await _striker.DidNotReceiveWithAnyArgs().ResetStrikeAsync(default!, default!, default);
    }

    [Fact]
    public async Task IgnoreSeeders_Unregistered_AtThreshold_MovesToCategory()
    {
        AddConfig(ignoreSeeders: true);
        _striker.StrikeAndCheckLimit(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ushort>(), StrikeType.DeadTorrent)
            .Returns(true);
        IIgnoreSeedersCapable service = CreateIgnoreSeedersService();
        ITorrentItemWrapper torrent = CreateTorrent("hash1", "movies", 5, health: TrackerHealth.Unregistered, addedOn: _timeProvider.GetUtcNow().AddDays(-30));
        List<ITorrentItemWrapper> downloads = new List<ITorrentItemWrapper> { torrent };

        await ProcessAsync(service, downloads);

        await _categoryChangeService.Received(1).ChangeCategoryAsync(service, torrent, "cleanuparr-dead", false);
    }

    [Fact]
    public async Task IgnoreSeeders_Unregistered_WithinGracePeriod_HoldsStrikes()
    {
        AddConfig(ignoreSeeders: true);
        IIgnoreSeedersCapable service = CreateIgnoreSeedersService();
        List<ITorrentItemWrapper> downloads = new List<ITorrentItemWrapper>
        {
            CreateTorrent("hash1", "movies", 0, health: TrackerHealth.Unregistered, addedOn: _timeProvider.GetUtcNow().AddMinutes(-10)),
        };

        await ProcessAsync(service, downloads);

        await _striker.DidNotReceiveWithAnyArgs().ResetStrikeAsync(default!, default!, default);
        await _striker.DidNotReceiveWithAnyArgs().StrikeAndCheckLimit(default!, default!, default, default);
    }

    [Fact]
    public async Task IgnoreSeeders_ClientNotCapable_UsesSeederCount()
    {
        AddConfig(ignoreSeeders: true);
        _striker.StrikeAndCheckLimit(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ushort>(), StrikeType.DeadTorrent)
            .Returns(false);
        List<ITorrentItemWrapper> downloads = new List<ITorrentItemWrapper>
        {
            CreateTorrent("hash1", "movies", 0, health: TrackerHealth.Working),
        };

        await ProcessAsync(_downloadService, downloads);

        await _striker.Received(1).StrikeAndCheckLimit("hash1", Arg.Any<string>(), (ushort)3, StrikeType.DeadTorrent);
    }
}
