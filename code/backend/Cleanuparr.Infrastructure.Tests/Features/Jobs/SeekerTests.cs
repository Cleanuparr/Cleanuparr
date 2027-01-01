using System.Net;
using System.Text.Json;
using Cleanuparr.Domain.Entities.Arr;
using Cleanuparr.Domain.Entities.Arr.Queue;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Events.Interfaces;
using Cleanuparr.Infrastructure.Features.Arr;
using Cleanuparr.Infrastructure.Features.Arr.Interfaces;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.Seeker;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Cleanuparr.Persistence.Models.Configuration.Seeker;
using Cleanuparr.Persistence.Models.State;
using Cleanuparr.Infrastructure.Realtime;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;
using SeekerJob = Cleanuparr.Infrastructure.Features.Jobs.Seeker;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs;

[Collection(JobHandlerCollection.Name)]
public class SeekerTests : IDisposable
{
    private readonly JobHandlerFixture _fixture;
    private readonly ILogger<SeekerJob> _logger;
    private readonly IRadarrClient _radarrClient;
    private readonly ISonarrClient _sonarrClient;
    private readonly ILidarrClient _lidarrClient;
    private readonly IChaptarrClient _chaptarrClient;
    private readonly ISportarrClient _sportarrClient;
    private readonly IWhisparrV2Client _whisparrV2Client;
    private readonly IWhisparrV3Client _whisparrV3Client;
    private readonly IDryRunInterceptor _dryRunInterceptor;
    private readonly IHostEnvironment _hostingEnvironment;
    private readonly IStatusNotifier _statusNotifier;
    private readonly SeekerCycleLock _cycleLock = new();

    public SeekerTests(JobHandlerFixture fixture)
    {
        _fixture = fixture;
        _fixture.RecreateDataContext();
        _fixture.ResetMocks();
        _logger = Substitute.For<ILogger<SeekerJob>>();
        _radarrClient = Substitute.For<IRadarrClient>();
        _sonarrClient = Substitute.For<ISonarrClient>();
        _lidarrClient = Substitute.For<ILidarrClient>();
        _chaptarrClient = Substitute.For<IChaptarrClient>();
        _sportarrClient = Substitute.For<ISportarrClient>();
        _whisparrV2Client = Substitute.For<IWhisparrV2Client>();
        _whisparrV3Client = Substitute.For<IWhisparrV3Client>();
        _dryRunInterceptor = Substitute.For<IDryRunInterceptor>();
        _hostingEnvironment = Substitute.For<IHostEnvironment>();
        _statusNotifier = Substitute.For<IStatusNotifier>();

        // Default: hub context setup

        // Default: development mode (skips jitter)
        _hostingEnvironment.EnvironmentName.Returns("Development");

        // Default: dry run disabled
        _dryRunInterceptor.IsDryRunEnabled().Returns(false);

        // Default: GetAllTagsAsync returns empty list
        _radarrClient
            .GetAllTagsAsync(Arg.Any<ArrInstance>())
            .Returns([]);
        _sonarrClient
            .GetAllTagsAsync(Arg.Any<ArrInstance>())
            .Returns([]);

        // Default: no recently grabbed movies/seasons
        _radarrClient
            .GetRecentlyGrabbedMovieIdsAsync(Arg.Any<ArrInstance>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns([]);
        _sonarrClient
            .GetRecentlyGrabbedEpisodesAsync(Arg.Any<ArrInstance>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns([]);

        // Default: no wanted items, overridden per test via StubRadarrWanted/StubSonarrWanted
        _radarrClient
            .GetMissingMoviesAsync(Arg.Any<ArrInstance>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns([]);
        _radarrClient
            .GetCutoffUnmetMoviesAsync(Arg.Any<ArrInstance>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns([]);
        _sonarrClient
            .GetMissingEpisodesAsync(Arg.Any<ArrInstance>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns([]);
        _sonarrClient
            .GetCutoffUnmetEpisodesAsync(Arg.Any<ArrInstance>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns([]);

        // Default: PublishSearchTriggered returns a Guid
        _fixture.EventPublisher
            .PublishSearchTriggered(
                Arg.Any<string>(),
                Arg.Any<SeekerSearchType>(),
                Arg.Any<SeekerSearchReason>(),
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                Arg.Any<SeekerContentKind?>())
            .Returns(Guid.NewGuid());
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }

    private SeekerJob CreateSut(IArrQueueReader? arrQueueReader = null)
    {
        return new SeekerJob(
            _logger,
            _fixture.DataContext,
            _fixture.EventsContext,
            _fixture.ArrClientFactory,
            arrQueueReader ?? _fixture.ArrQueueReader,
            _fixture.EventPublisher,
            _dryRunInterceptor,
            _hostingEnvironment,
            _fixture.TimeProvider,
            _statusNotifier,
            _cycleLock,
            new SeekerUnitEvaluator(
                Substitute.For<ILogger<SeekerUnitEvaluator>>(),
                _fixture.EventsContext,
                _radarrClient,
                _sonarrClient,
                _lidarrClient,
                _chaptarrClient,
                _sportarrClient,
                _whisparrV2Client,
                _whisparrV3Client,
                _fixture.TimeProvider)
        );
    }

    private static async IAsyncEnumerable<T> ToAsyncEnumerable<T>(IEnumerable<T> items)
    {
        foreach (T item in items)
        {
            yield return item;
        }

        await Task.CompletedTask;
    }

    private static async IAsyncEnumerable<SearchableMovie> ThrowsCancellationAfterFirstMovie(CancellationTokenSource cts)
    {
        yield return new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] };
        await Task.CompletedTask;
        cts.Cancel();
        throw new OperationCanceledException(cts.Token);
    }

    /// <summary>
    /// Stubs the Radarr wanted-list reads from a movie list the way /movie used to: missing = !HasFile, cutoff unmet = MovieFile.QualityCutoffNotMet.
    /// </summary>
    private void StubRadarrWanted(ArrInstance instance, List<SearchableMovie> movies)
    {
        List<SearchableMovie> missing = movies.Where(m => !m.HasFile).ToList();
        List<SearchableMovie> cutoffUnmet = movies.Where(m => m.MovieFile?.QualityCutoffNotMet ?? false).ToList();

        _radarrClient
            .GetMissingMoviesAsync(Arg.Is<ArrInstance>(a => a.Id == instance.Id), true, Arg.Any<CancellationToken>())
            .Returns(missing.Where(m => m.Monitored).ToList());
        _radarrClient
            .GetMissingMoviesAsync(Arg.Is<ArrInstance>(a => a.Id == instance.Id), false, Arg.Any<CancellationToken>())
            .Returns(missing.Where(m => !m.Monitored).ToList());

        _radarrClient
            .GetCutoffUnmetMoviesAsync(Arg.Is<ArrInstance>(a => a.Id == instance.Id), true, Arg.Any<CancellationToken>())
            .Returns(cutoffUnmet.Where(m => m.Monitored).ToList());
        _radarrClient
            .GetCutoffUnmetMoviesAsync(Arg.Is<ArrInstance>(a => a.Id == instance.Id), false, Arg.Any<CancellationToken>())
            .Returns(cutoffUnmet.Where(m => !m.Monitored).ToList());
    }

    /// <summary>
    /// Stubs the Sonarr missing/cutoff-unmet episode reads from explicit candidate lists.
    /// </summary>
    private void StubSonarrWanted(ArrInstance instance, List<SearchableEpisode> missingCandidates, List<SearchableEpisode>? cutoffUnmetCandidates = null)
    {
        cutoffUnmetCandidates ??= [];

        _sonarrClient
            .GetMissingEpisodesAsync(Arg.Is<ArrInstance>(a => a.Id == instance.Id), true, Arg.Any<CancellationToken>())
            .Returns(missingCandidates.Where(e => e.Monitored).ToList());
        _sonarrClient
            .GetMissingEpisodesAsync(Arg.Is<ArrInstance>(a => a.Id == instance.Id), false, Arg.Any<CancellationToken>())
            .Returns(missingCandidates.Where(e => !e.Monitored).ToList());

        _sonarrClient
            .GetCutoffUnmetEpisodesAsync(Arg.Is<ArrInstance>(a => a.Id == instance.Id), true, Arg.Any<CancellationToken>())
            .Returns(cutoffUnmetCandidates.Where(e => e.Monitored).ToList());
        _sonarrClient
            .GetCutoffUnmetEpisodesAsync(Arg.Is<ArrInstance>(a => a.Id == instance.Id), false, Arg.Any<CancellationToken>())
            .Returns(cutoffUnmetCandidates.Where(e => !e.Monitored).ToList());
    }

    #region ExecuteAsync Tests

    [Fact]
    public async Task ExecuteAsync_WhenSearchDisabled_ReturnsEarly()
    {
        // Arrange — disable search in the seeded config
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = false;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — no search triggered, no arr client interaction
        _fixture.ArrClientFactory.DidNotReceive()
            .GetClient(Arg.Any<InstanceType>(), Arg.Any<float>());
        await _fixture.EventPublisher.DidNotReceive()
            .PublishSearchTriggered(
                Arg.Any<string>(),
                Arg.Any<SeekerSearchType>(),
                Arg.Any<SeekerSearchReason>(),
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                Arg.Any<SeekerContentKind?>());
    }

    [Fact]
    public async Task ExecuteAsync_WhenProactiveSearchDisabled_SkipsProactiveSearch()
    {
        // Arrange — search enabled but proactive disabled, no queue items
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = false;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — no arr client interaction (no replacement items, proactive disabled)
        _fixture.ArrClientFactory.DidNotReceive()
            .GetClient(Arg.Any<InstanceType>(), Arg.Any<float>());
        await _fixture.EventPublisher.DidNotReceive()
            .PublishSearchTriggered(
                Arg.Any<string>(),
                Arg.Any<SeekerSearchType>(),
                Arg.Any<SeekerSearchReason>(),
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                Arg.Any<SeekerContentKind?>());
    }

    [Fact]
    public async Task ExecuteAsync_DuringQuietHours_SkipsProactiveSearch()
    {
        IArrClient mockArrClient = await ArrangeRadarrProactiveSearchAsync(new TimeOnly(23, 0), new TimeOnly(1, 0));

        await CreateSut().ExecuteAsync();

        await mockArrClient.DidNotReceive().SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
        _fixture.ArrClientFactory.DidNotReceive().GetClient(Arg.Any<InstanceType>(), Arg.Any<float>());
    }

    [Fact]
    public async Task ExecuteAsync_OutsideQuietHours_RunsProactiveSearch()
    {
        IArrClient mockArrClient = await ArrangeRadarrProactiveSearchAsync(new TimeOnly(1, 0), new TimeOnly(2, 0));

        await CreateSut().ExecuteAsync();

        await mockArrClient.Received(1).SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_QuietHours_UsesLocalTime()
    {
        // Local 05:00 (UTC+5) sits inside 04:00-06:00, UTC 00:00 does not
        _fixture.TimeProvider.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(5), "test", "test"));
        IArrClient mockArrClient = await ArrangeRadarrProactiveSearchAsync(new TimeOnly(4, 0), new TimeOnly(6, 0));

        await CreateSut().ExecuteAsync();

        await mockArrClient.DidNotReceive().SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_WhenQuietHoursStartMidRun_StopsBeforeSearching()
    {
        IArrClient mockArrClient = await ArrangeRadarrProactiveSearchAsync(new TimeOnly(0, 30), new TimeOnly(2, 0));
        ArrInstance radarrInstance = await _fixture.DataContext.ArrInstances.FirstAsync();
        List<SearchableMovie> movies =
        [
            new SearchableMovie { Id = 1, Title = "Movie", Status = "released", Monitored = true, Tags = [] }
        ];
        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                _fixture.TimeProvider.Advance(TimeSpan.FromHours(1));
                return ToAsyncEnumerable<SearchableMovie>(movies);
            });

        await CreateSut().ExecuteAsync();

        await mockArrClient.DidNotReceive().SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());

        _fixture.DataContext.ChangeTracker.Clear();
        SeekerInstanceConfig instanceConfig = await _fixture.DataContext.SeekerInstanceConfigs.FirstAsync();
        instanceConfig.LastProcessedAt.ShouldBeNull();
    }

    [Fact]
    public async Task ExecuteAsync_WhenQuietHoursStartMidRun_SkipsRemainingInstances()
    {
        IArrClient mockArrClient = await ArrangeRadarrProactiveSearchAsync(new TimeOnly(0, 30), new TimeOnly(2, 0));
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.UseRoundRobin = false;
        ArrInstance secondInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext, "http://radarr2:7878");
        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = secondInstance.Id,
            ArrInstance = secondInstance,
            Enabled = true,
            MonitoredOnly = true
        });
        await _fixture.DataContext.SaveChangesAsync();

        List<SearchableMovie> movies =
        [
            new SearchableMovie { Id = 1, Title = "Movie", Status = "released", Monitored = true, Tags = [] }
        ];
        _radarrClient
            .StreamAllMoviesAsync(Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                _fixture.TimeProvider.Advance(TimeSpan.FromHours(1));
                return ToAsyncEnumerable<SearchableMovie>(movies);
            });

        await CreateSut().ExecuteAsync();

        _radarrClient.Received(1).StreamAllMoviesAsync(Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>());
        await mockArrClient.DidNotReceive().SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_DuringQuietHours_StillProcessesReplacement()
    {
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        config.QuietHoursEnabled = true;
        config.QuietHoursStart = new TimeOnly(23, 0);
        config.QuietHoursEnd = new TimeOnly(1, 0);

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = radarrInstance.Id,
            ItemId = 42,
            Title = "Test Movie",
            CreatedAt = DateTime.UtcNow
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);
        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        await CreateSut().ExecuteAsync();

        await mockArrClient.Received(1).SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());
    }

    /// <summary>
    /// Arranges one enabled Radarr instance with a single missing movie, quiet hours on.
    /// The fake clock starts at midnight UTC.
    /// </summary>
    private async Task<IArrClient> ArrangeRadarrProactiveSearchAsync(TimeOnly quietStart, TimeOnly quietEnd)
    {
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        config.QuietHoursEnabled = true;
        config.QuietHoursStart = quietStart;
        config.QuietHoursEnd = quietEnd;

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = true
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        List<SearchableMovie> movies =
        [
            new SearchableMovie { Id = 1, Title = "Movie", Status = "released", Monitored = true, Tags = [] }
        ];
        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>(movies));
        StubRadarrWanted(radarrInstance, movies);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);
        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        return mockArrClient;
    }

    [Theory]
    [InlineData(null, "http://radarr:7878/")]
    [InlineData("https://radarr.example.com", "https://radarr.example.com/")]
    public async Task ExecuteAsync_ProactiveSearchUsesExternalOrInternalArrUrlInContext(string? externalUrl, string expectedUrl)
    {
        // Arrange
        await ArrangeRadarrProactiveSearchAsync(new TimeOnly(1, 0), new TimeOnly(2, 0));
        ArrInstance radarrInstance = await _fixture.DataContext.ArrInstances.FirstAsync();
        radarrInstance.ExternalUrl = externalUrl is null ? null : new Uri(externalUrl);
        await _fixture.DataContext.SaveChangesAsync();

        Uri? capturedUrl = null;
        _fixture.ArrQueueReader
            .When(reader => reader.ReadAllAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>()))
            .Do(call => capturedUrl = ContextProvider.Get<Uri>(ContextProvider.Keys.ArrInstanceUrl));

        // Act
        await CreateSut().ExecuteAsync();

        // Assert
        capturedUrl.ShouldBe(new Uri(expectedUrl));
    }

    [Fact]
    public async Task ExecuteAsync_WhenReplacementItemExists_ProcessesReplacementFirst()
    {
        // Arrange
        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = radarrInstance.Id,
            ItemId = 42,
            Title = "Test Movie",
            CreatedAt = DateTime.UtcNow
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — search was triggered for the replacement item
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        await _fixture.EventPublisher.Received(1)
            .PublishSearchTriggered(
                "Test Movie",
                SeekerSearchType.Replacement,
                SeekerSearchReason.Replacement,
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                Arg.Any<SeekerContentKind?>());

        // Replacement item should be removed from the queue
        var remaining = await _fixture.EventsContext.SearchQueue.CountAsync();
        remaining.ShouldBe(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_SkipsReplacementQueuedInTheOtherMode(bool isDryRun)
    {
        // Arrange
        _dryRunInterceptor.IsDryRunEnabled().Returns(isDryRun);

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = radarrInstance.Id,
            ItemId = 42,
            Title = "Test Movie",
            IsDryRun = !isDryRun,
            CreatedAt = DateTime.UtcNow
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());

        int remaining = await _fixture.EventsContext.SearchQueue.CountAsync();
        remaining.ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_WhenDryRunEnabled_DequeuesDryRunReplacement()
    {
        // Arrange
        _dryRunInterceptor.IsDryRunEnabled().Returns(true);

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = radarrInstance.Id,
            ItemId = 42,
            Title = "Test Movie",
            IsDryRun = true,
            CreatedAt = DateTime.UtcNow
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(0L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        int remaining = await _fixture.EventsContext.SearchQueue.CountAsync();
        remaining.ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_WhenActiveDownloadLimitReached_SkipsInstance()
    {
        // Arrange — enable proactive search with a Radarr instance
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        // Add a SeekerInstanceConfig with ActiveDownloadLimit = 2
        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            ActiveDownloadLimit = 2
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        // Return 2 queue items with SizeLeft > 0 (actively downloading), which meets the limit
        QueueRecord[] activeDownloads =
        [
            new() { Id = 1, Title = "Download 1", DownloadId = "hash1", Protocol = "torrent", SizeLeft = 1000, MovieId = 10, TrackedDownloadState = "downloading" },
            new() { Id = 2, Title = "Download 2", DownloadId = "hash2", Protocol = "torrent", SizeLeft = 2000, MovieId = 20, TrackedDownloadState = "downloading" }
        ];
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(activeDownloads.ToList());

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — no search triggered because active downloads >= limit
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());

        await _fixture.EventPublisher.DidNotReceive()
            .PublishSearchTriggered(
                Arg.Any<string>(),
                SeekerSearchType.Proactive,
                Arg.Any<SeekerSearchReason>(),
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                Arg.Any<SeekerContentKind?>());
    }

    [Fact]
    public async Task ExecuteAsync_WhenActiveDownloadLimitNotReached_BecauseSameDownloadId_DoesNotSkip()
    {
        // Arrange — season pack: 2 queue records share the same DownloadId, so it's 1 unique download
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            ActiveDownloadLimit = 2
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        // 2 queue records with the same DownloadId (season pack) — only 1 unique download
        QueueRecord[] activeDownloads =
        [
            new() { Id = 1, Title = "Episode 1", DownloadId = "same-hash", Protocol = "torrent", SizeLeft = 1000, MovieId = 10, TrackedDownloadState = "downloading" },
            new() { Id = 2, Title = "Episode 2", DownloadId = "same-hash", Protocol = "torrent", SizeLeft = 2000, MovieId = 20, TrackedDownloadState = "downloading" }
        ];
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(activeDownloads.ToList());

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — search should NOT be skipped because only 1 unique download (< limit of 2)
        // The cycle completes (no eligible items) but the point is it wasn't blocked by the limit
        _fixture.DataContext.ChangeTracker.Clear();
        var instanceConfig = await _fixture.DataContext.SeekerInstanceConfigs.FirstAsync();
        instanceConfig.LastProcessedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task ExecuteAsync_ActiveDownloadLimit_IgnoresRecordsWithoutDownloadId()
    {
        // Arrange — pending releases have no download id and are not in a download client
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            ActiveDownloadLimit = 1
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        QueueRecord[] pendingReleases =
        [
            new() { Id = 1, Title = "Pending 1", Protocol = "torrent", SizeLeft = 1000, MovieId = 10, Status = "delay" },
            new() { Id = 2, Title = "Pending 2", Protocol = "torrent", SizeLeft = 2000, MovieId = 20, Status = "delay" }
        ];
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(pendingReleases.ToList());

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — the limit of 1 must not be tripped by records that have no download id
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        var instanceConfig = await _fixture.DataContext.SeekerInstanceConfigs.FirstAsync();
        instanceConfig.LastProcessedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task ExecuteAsync_ActiveDownloadLimit_CountsDownloadingRecordsWithoutSize()
    {
        // Arrange: magnets without metadata report SizeLeft = 0 while still downloading
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            ActiveDownloadLimit = 2
        });
        await _fixture.DataContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        QueueRecord[] metadataDownloads =
        [
            new() { Id = 1, Title = "Magnet 1", DownloadId = "hash1", Protocol = "torrent", SizeLeft = 0, MovieId = 10, TrackedDownloadState = "downloading" },
            new() { Id = 2, Title = "Magnet 2", DownloadId = "hash2", Protocol = "torrent", SizeLeft = 0, MovieId = 20, TrackedDownloadState = "downloading" }
        ];
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(metadataDownloads.ToList());

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_ReplacementSearchWithoutCommandId_PublishesUntrackedSearch()
    {
        // Arrange
        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = radarrInstance.Id,
            ItemId = 42,
            Title = "Test Movie",
            CreatedAt = DateTime.UtcNow
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns((long?)null);
        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        // Act
        await CreateSut().ExecuteAsync();

        // Assert
        await _fixture.EventPublisher.Received(1)
            .PublishSearchTriggered(
                "Test Movie",
                SeekerSearchType.Replacement,
                SeekerSearchReason.Replacement,
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                Arg.Any<SeekerContentKind?>(),
                isTracked: false);
        (await _fixture.EventsContext.SeekerCommandTrackers.CountAsync()).ShouldBe(0);
        (await _fixture.EventsContext.SearchQueue.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_ProactiveSearchWithoutCommandId_RecordsTheSearch()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = true
        });
        await _fixture.DataContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        List<SearchableMovie> movies =
        [
            new SearchableMovie { Id = 1, Title = "Movie", Status = "released", Monitored = true, Tags = [] }
        ];
        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>(movies));
        StubRadarrWanted(radarrInstance, movies);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns((long?)null);
        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        // Act
        await CreateSut().ExecuteAsync();

        // Assert
        await _fixture.EventPublisher.Received(1)
            .PublishSearchTriggered(
                "Movie",
                SeekerSearchType.Proactive,
                Arg.Any<SeekerSearchReason>(),
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                Arg.Any<SeekerContentKind?>(),
                isTracked: false);
        SeekerHistory history = await _fixture.EventsContext.SeekerHistory.SingleAsync();
        history.ExternalItemId.ShouldBe(1);
        (await _fixture.EventsContext.SeekerCommandTrackers.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_ActiveDownloadLimit_IgnoresCompletedRecords()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            ActiveDownloadLimit = 1
        });
        await _fixture.DataContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        QueueRecord[] completedDownloads =
        [
            new() { Id = 1, Title = "Finished 1", DownloadId = "hash1", Protocol = "torrent", SizeLeft = 0, MovieId = 20, TrackedDownloadState = "importPending" }
        ];
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(completedDownloads.ToList());

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_ExcludesMoviesAlreadyInQueue()
    {
        // Arrange — proactive search enabled with 3 movies, one already in queue
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        // Movie 2 is already in the download queue
        QueueRecord[] queuedRecords =
        [
            new() { Id = 1, Title = "Movie 2 Download", DownloadId = "hash1", Protocol = "torrent", SizeLeft = 1000, MovieId = 2, TrackedDownloadState = "downloading" }
        ];
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(queuedRecords.ToList());

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Movie 3", Status = "released", Monitored = true, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Movie 3", Status = "released", Monitored = true, Tags = [] }
            ]);

        HashSet<SearchItem>? capturedSearchItems = null;
        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItems = [ci.ArgAt<SearchItem>(1)];
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — search was triggered, but NOT for movie 2
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        capturedSearchItems.ShouldNotBeNull();
        capturedSearchItems.ShouldNotContain(item => item.Id == 2);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_PropagatesCancellationFromStream()
    {
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        using CancellationTokenSource cts = new();
        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ThrowsCancellationAfterFirstMovie(cts));

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        await Should.ThrowAsync<OperationCanceledException>(() => sut.ExecuteAsync(cts.Token));
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_PropagatesCancellationFromMissingEpisodesFetch()
    {
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Series Ten", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 5 } }
            ]));

        using CancellationTokenSource cts = new();
        _sonarrClient
            .GetMissingEpisodesAsync(Arg.Any<ArrInstance>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                cts.Cancel();
                return Task.FromException<List<SearchableEpisode>>(new OperationCanceledException(cts.Token));
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        await Should.ThrowAsync<OperationCanceledException>(() => sut.ExecuteAsync(cts.Token));
    }

    [Fact]
    public async Task ExecuteAsync_PendingQueueRead_CancelsAtOnceWithoutLoggingArrError()
    {
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient arrClient = Substitute.For<IArrClient>();
        _fixture.ArrClientFactory.GetClient(InstanceType.Radarr, Arg.Any<float>()).Returns(arrClient);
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
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => execute.WaitAsync(TimeSpan.FromSeconds(30)));
        _logger.HasNoLogContaining(LogLevel.Warning, "failed to read queue").ShouldBeTrue();
        _logger.HasNoLogContaining(LogLevel.Error, "failed to read queue").ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_DoesNotExcludeImportFailedItems()
    {
        // Arrange — movie in queue with importFailed state should still be searchable
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        // Movie 1 is in queue but with importFailed state — should NOT be excluded
        QueueRecord[] queuedRecords =
        [
            new() { Id = 1, Title = "Movie 1 Download", DownloadId = "hash1", Protocol = "torrent", SizeLeft = 0, MovieId = 1, TrackedDownloadState = "importFailed" }
        ];
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(queuedRecords.ToList());

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — search was triggered for movie 1 (importFailed does not exclude)
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_ExcludesSeasonsAlreadyInQueue()
    {
        // Arrange — series with 2 seasons, season 1 in queue
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            SonarrSearchMode = SonarrSearchMode.Season
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        // Season 1 of series 10 is in the queue
        QueueRecord[] queuedRecords =
        [
            new() { Id = 1, Title = "Series Episode", DownloadId = "hash1", Protocol = "torrent", SizeLeft = 1000, SeriesId = 10, SeasonNumber = 1, TrackedDownloadState = "downloading" }
        ];
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(queuedRecords.ToList());

        _sonarrClient
            .StreamAllSeriesAsync(Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 20, EpisodeFileCount = 10 } }
            ]));

        // Use dates relative to FakeTimeProvider (defaults to Jan 1, 2000)
        var pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 100, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false },
            new SearchableEpisode { Id = 101, SeriesId = 10, SeasonNumber = 2, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — season 2 was searched (season 1 excluded because it's in queue)
        await mockArrClient.Received(1)
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());

        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.Id.ShouldBe(2); // Season 2
        capturedSearchItem.SeriesId.ShouldBe(10);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_MultipleCandidates_SelectsCorrectSeriesById()
    {
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            SonarrSearchMode = SonarrSearchMode.Season
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Series Ten", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 9 } },
                new SearchableSeries { Id = 20, Title = "Series Twenty", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 5 } },
                new SearchableSeries { Id = 30, Title = "Series Thirty", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 9 } }
            ]));

        var pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);

        // Series 10 and 30 are fully downloaded (no missing episodes); only series 20 has one missing
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 902, SeriesId = 20, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        await sut.ExecuteAsync();

        await mockArrClient.Received(1)
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());

        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.SeriesId.ShouldBe(20);
        capturedSearchItem.Id.ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_QueueFetchFails_SkipsInstanceWithoutSearching()
    {
        // Arrange — queue fetch throws, instance should be skipped for this run
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        // Queue fetch fails
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("Connection refused"));

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — instance skipped entirely, no search sent or recorded
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());

        await _fixture.EventPublisher.DidNotReceive()
            .PublishSearchTriggered(
                Arg.Any<string>(),
                SeekerSearchType.Proactive,
                Arg.Any<SeekerSearchReason>(),
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                Arg.Any<SeekerContentKind?>());
    }

    #endregion

    #region Radarr Proactive Search Filters

    [Fact]
    public async Task ExecuteAsync_Radarr_MonitoredOnlyTrue_ExcludesUnmonitoredMovies()
    {
        // Arrange — MonitoredOnly is true by default
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = true
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Monitored Movie", Status = "released", Monitored = true, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Unmonitored Movie", Status = "released", Monitored = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Monitored Movie", Status = "released", Monitored = true, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Unmonitored Movie", Status = "released", Monitored = false, Tags = [] }
            ]);

        HashSet<SearchItem>? capturedSearchItems = null;
        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItems = [ci.ArgAt<SearchItem>(1)];
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — only monitored movie searched
        capturedSearchItems.ShouldNotBeNull();
        capturedSearchItems.ShouldNotContain(item => item.Id == 2);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_SkipTags_ExcludesMoviesWithMatchingTags()
    {
        // Arrange
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            SkipTags = ["no-search"]
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Normal Movie", Status = "released", Monitored = true, Tags = [1] },
                new SearchableMovie { Id = 2, Title = "Skipped Movie", Status = "released", Monitored = true, Tags = [2, 1] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Normal Movie", Status = "released", Monitored = true, Tags = [1] },
                new SearchableMovie { Id = 2, Title = "Skipped Movie", Status = "released", Monitored = true, Tags = [2, 1] }
            ]);

        _radarrClient
            .GetAllTagsAsync(radarrInstance)
            .Returns(
            [
                new Tag { Id = 1, Label = "movies" },
                new Tag { Id = 2, Label = "no-search" }
            ]);

        HashSet<SearchItem>? capturedSearchItems = null;
        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItems = [ci.ArgAt<SearchItem>(1)];
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — movie with skip tag excluded
        capturedSearchItems.ShouldNotBeNull();
        capturedSearchItems.ShouldNotContain(item => item.Id == 2);
        capturedSearchItems.ShouldContain(item => item.Id == 1);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_IncludeTags_SearchesOnlyTaggedMoviesAndSkipTagsWin()
    {
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            IncludeTags = ["wanted", "keep"],
            SkipTags = ["no-search"]
        });
        await _fixture.DataContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        List<SearchableMovie> taggedMovies =
        [
            new SearchableMovie { Id = 1, Title = "Untagged", Status = "released", Monitored = true, Tags = [] },
            new SearchableMovie { Id = 2, Title = "Wanted", Status = "released", Monitored = true, Tags = [1] },
            new SearchableMovie { Id = 3, Title = "Keep in other case", Status = "released", Monitored = true, Tags = [2] },
            new SearchableMovie { Id = 4, Title = "Wanted but skipped", Status = "released", Monitored = true, Tags = [1, 3] },
            new SearchableMovie { Id = 5, Title = "Unknown tag id", Status = "released", Monitored = true, Tags = [99] }
        ];
        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(_ => ToAsyncEnumerable<SearchableMovie>(taggedMovies));
        StubRadarrWanted(radarrInstance, taggedMovies);

        _radarrClient
            .GetAllTagsAsync(radarrInstance)
            .Returns([
                new Tag { Id = 1, Label = "wanted" },
                new Tag { Id = 2, Label = "KEEP" },
                new Tag { Id = 3, Label = "no-search" }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        for (int i = 0; i < 6; i++)
        {
            await sut.ExecuteAsync();
        }

        List<long> searchedIds = await _fixture.EventsContext.SeekerHistory
            .Where(h => h.ArrInstanceId == radarrInstance.Id)
            .Select(h => h.ExternalItemId)
            .ToListAsync();

        searchedIds.Order().ShouldBe([2L, 3L]);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_IncludeTags_SearchesNothingWhenNoMovieCarriesTheTag()
    {
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            IncludeTags = ["not-in-arr"]
        });
        await _fixture.DataContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Tagged", Status = "released", Monitored = true, Tags = [1] },
                new SearchableMovie { Id = 2, Title = "Untagged", Status = "released", Monitored = true, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Tagged", Status = "released", Monitored = true, Tags = [1] },
                new SearchableMovie { Id = 2, Title = "Untagged", Status = "released", Monitored = true, Tags = [] }
            ]);

        _radarrClient
            .GetAllTagsAsync(radarrInstance)
            .Returns([new Tag { Id = 1, Label = "movies" }]);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        await sut.ExecuteAsync();

        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_SkipTags_TagIdBoundaryIsRespected()
    {
        // Arrange — skip tag id 1 must NOT accidentally match tag id 11 or 110 via substring.
        // The stage table stores tags as ",1,2,3," so the LIKE filter looks for ",1," not "1".
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            SkipTags = ["skip-me"]
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 100, Title = "Has tag 1 (skip)", Status = "released", Monitored = true, Tags = [1] },
                new SearchableMovie { Id = 101, Title = "Has tag 11 (keep)", Status = "released", Monitored = true, Tags = [11] },
                new SearchableMovie { Id = 102, Title = "Has tag 110 (keep)", Status = "released", Monitored = true, Tags = [110] },
                new SearchableMovie { Id = 103, Title = "No tags (keep)", Status = "released", Monitored = true, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 100, Title = "Has tag 1 (skip)", Status = "released", Monitored = true, Tags = [1] },
                new SearchableMovie { Id = 101, Title = "Has tag 11 (keep)", Status = "released", Monitored = true, Tags = [11] },
                new SearchableMovie { Id = 102, Title = "Has tag 110 (keep)", Status = "released", Monitored = true, Tags = [110] },
                new SearchableMovie { Id = 103, Title = "No tags (keep)", Status = "released", Monitored = true, Tags = [] }
            ]);

        _radarrClient
            .GetAllTagsAsync(radarrInstance)
            .Returns([
                new Tag { Id = 1, Label = "skip-me" },
                new Tag { Id = 11, Label = "other" },
                new Tag { Id = 110, Label = "another" }
            ]);

        HashSet<SearchItem>? captured = null;
        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                captured = [ci.ArgAt<SearchItem>(1)];
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act — run until all eligible are searched. Seeker processes one per run.
        for (int i = 0; i < 5; i++)
        {
            await sut.ExecuteAsync();
        }

        // Assert — tag 1 excluded, tag 11 / 110 / no-tags all eligible
        var searchedIds = await _fixture.EventsContext.SeekerHistory
            .Where(h => h.ArrInstanceId == radarrInstance.Id)
            .Select(h => h.ExternalItemId)
            .ToListAsync();

        searchedIds.ShouldNotContain(100L); // skip-tag 1 correctly excluded
        searchedIds.ShouldContain(101L);    // tag 11 not a false positive
        searchedIds.ShouldContain(102L);    // tag 110 not a false positive
        searchedIds.ShouldContain(103L);    // no tags
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_GracePeriod_NoReleaseDatesTreatsAsReleased()
    {
        // Arrange — movie with all three release date fields null should pass the grace-period
        // filter (the original IsMoviePastGracePeriod returned true for null dates).
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        config.PostReleaseGraceHours = 24;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie
                {
                    Id = 200, Title = "No dates", Status = "released", Monitored = true,
                    DigitalRelease = null, PhysicalRelease = null, InCinemas = null,
                }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie
                {
                    Id = 200, Title = "No dates", Status = "released", Monitored = true,
                    DigitalRelease = null, PhysicalRelease = null, InCinemas = null,
                }
            ]);

        _radarrClient.GetAllTagsAsync(radarrInstance).Returns([]);

        HashSet<SearchItem>? captured = null;
        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                captured = [ci.ArgAt<SearchItem>(1)];
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — the movie with no dates passes grace period and is eligible
        captured.ShouldNotBeNull();
        captured.ShouldContain(item => item.Id == 200);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_MissingOnly_ExcludesMoviesWithFiles()
    {
        // Arrange — both UseCutoff and UseCustomFormatScore disabled: only missing movies should be searched
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = false,
            UseCustomFormatScore = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Missing Movie", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Has File", Status = "released", Monitored = true, HasFile = true, MovieFile = new MovieFileInfo { Id = 200, QualityCutoffNotMet = false }, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Also Has File", Status = "released", Monitored = true, HasFile = true, MovieFile = new MovieFileInfo { Id = 300, QualityCutoffNotMet = true }, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Missing Movie", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Has File", Status = "released", Monitored = true, HasFile = true, MovieFile = new MovieFileInfo { Id = 200, QualityCutoffNotMet = false }, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Also Has File", Status = "released", Monitored = true, HasFile = true, MovieFile = new MovieFileInfo { Id = 300, QualityCutoffNotMet = true }, Tags = [] }
            ]);

        SearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1);
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — only the missing movie should be searched; movies with files must be excluded
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.Id.ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_UseCutoff_SkipsCutoffMetMovies()
    {
        // Arrange — enable cutoff filtering: only movies with QualityCutoffNotMet should be searched
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = true
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Missing Movie", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Cutoff Met", Status = "released", Monitored = true, HasFile = true, MovieFile = new MovieFileInfo { Id = 200, QualityCutoffNotMet = false }, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Cutoff Not Met", Status = "released", Monitored = true, HasFile = true, MovieFile = new MovieFileInfo { Id = 300, QualityCutoffNotMet = true }, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Missing Movie", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Cutoff Met", Status = "released", Monitored = true, HasFile = true, MovieFile = new MovieFileInfo { Id = 200, QualityCutoffNotMet = false }, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Cutoff Not Met", Status = "released", Monitored = true, HasFile = true, MovieFile = new MovieFileInfo { Id = 300, QualityCutoffNotMet = true }, Tags = [] }
            ]);

        HashSet<SearchItem>? capturedSearchItems = null;
        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItems = [ci.ArgAt<SearchItem>(1)];
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — movie with cutoff met should be excluded; missing + cutoff not met should be eligible
        capturedSearchItems.ShouldNotBeNull();
        capturedSearchItems.ShouldNotContain(item => item.Id == 2);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_CycleComplete_StartsNewCycle()
    {
        // Arrange — all candidate movies are already in search history for current cycle
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();
        var now = _fixture.TimeProvider.GetUtcNow().UtcDateTime;

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId
        });

        // Add history entries for both movies in the current cycle
        // Use dates relative to FakeTimeProvider and far enough back to exceed default MinCycleTimeDays
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 1,
            ItemType = InstanceType.Radarr,
            CycleId = currentCycleId,
            LastSearchedAt = now.AddDays(-10),
            ItemTitle = "Movie 1"
        });
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 2,
            ItemType = InstanceType.Radarr,
            CycleId = currentCycleId,
            LastSearchedAt = now.AddDays(-10),
            ItemTitle = "Movie 2"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — search was triggered (new cycle started) and the CycleId changed
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        _fixture.DataContext.ChangeTracker.Clear();
        var instanceConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .FirstAsync(s => s.ArrInstanceId == radarrInstance.Id);
        instanceConfig.CurrentCycleId.ShouldNotBe(currentCycleId);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_LiveRun_IgnoresDryRunHistory_SearchesItemAgain()
    {
        // Arrange - a dry run searched this movie in the current cycle
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();
        var now = _fixture.TimeProvider.GetUtcNow().UtcDateTime;

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId
        });

        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 1,
            ItemType = InstanceType.Radarr,
            CycleId = currentCycleId,
            LastSearchedAt = now,
            ItemTitle = "Movie 1",
            IsDryRun = true
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        // Live run
        _dryRunInterceptor.IsDryRunEnabled().Returns(false);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert - live run ignores the dry-run row and searches the item
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());
    }

    #endregion

    #region Round-Robin

    [Fact]
    public async Task ExecuteAsync_RoundRobin_SelectsOldestProcessedInstance()
    {
        // Arrange — two Radarr instances, round-robin should pick the oldest processed one
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        config.UseRoundRobin = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance1 = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext, "http://radarr1:7878");
        var radarrInstance2 = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext, "http://radarr2:7878");

        // Instance 1 was processed recently, instance 2 was processed long ago
        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance1.Id,
            ArrInstance = radarrInstance1,
            Enabled = true,
            MonitoredOnly = false,
            LastProcessedAt = DateTime.UtcNow
        });
        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance2.Id,
            ArrInstance = radarrInstance2,
            Enabled = true,
            MonitoredOnly = false,
            LastProcessedAt = DateTime.UtcNow.AddHours(-24)
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        // Return movies for both instances — only instance 2 should be called
        _radarrClient
            .StreamAllMoviesAsync(Arg.Is<ArrInstance>(a => a.Id == radarrInstance2.Id), Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] }]));
        StubRadarrWanted(radarrInstance2, [new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] }]);

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        _radarrClient.Received(1)
            .StreamAllMoviesAsync(Arg.Is<ArrInstance>(a => a.Id == radarrInstance2.Id), Arg.Any<CancellationToken>());
        _radarrClient.DidNotReceive()
            .StreamAllMoviesAsync(Arg.Is<ArrInstance>(a => a.Id == radarrInstance1.Id), Arg.Any<CancellationToken>());
    }

    #endregion

    private async Task<(ArrInstance Instance, IArrClient Client)> ArrangeReplacementQueueAsync(params SearchQueueItem[] items)
    {
        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        foreach (SearchQueueItem item in items)
        {
            item.ArrInstanceId = radarrInstance.Id;
            _fixture.EventsContext.SearchQueue.Add(item);
        }

        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        return (radarrInstance, mockArrClient);
    }

    #region Replacement Edge Cases

    [Fact]
    public async Task ExecuteAsync_ReplacementItem_MissingArrInstance_RemovesFromQueue()
    {
        // Arrange — replacement item references an instance that no longer exists
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        // Add a valid instance to create the queue item with its ID, then detach it
        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var instanceId = radarrInstance.Id;

        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = instanceId,
            ItemId = 42,
            Title = "Orphaned Movie",
            CreatedAt = DateTime.UtcNow
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        // Now remove the arr instance to simulate deletion
        _fixture.DataContext.ArrInstances.Remove(radarrInstance);
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — queue item should be cleaned up
        var remaining = await _fixture.EventsContext.SearchQueue.CountAsync();
        remaining.ShouldBe(0);

        // No search should have been triggered
        await _fixture.EventPublisher.DidNotReceive()
            .PublishSearchTriggered(
                Arg.Any<string>(),
                Arg.Any<SeekerSearchType>(),
                Arg.Any<SeekerSearchReason>(),
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                Arg.Any<SeekerContentKind?>());
    }

    [Fact]
    public async Task ExecuteAsync_ReplacementItem_DisabledArrInstance_RemovesItemWithoutSearching()
    {
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext, enabled: false);
        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = radarrInstance.Id,
            ItemId = 42,
            Title = "Disabled Movie",
            CreatedAt = DateTime.UtcNow
        });
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        await CreateSut().ExecuteAsync();

        await mockArrClient.DidNotReceive().SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
        await _fixture.EventPublisher.DidNotReceive()
            .PublishSearchTriggered(
                Arg.Any<string>(),
                Arg.Any<SeekerSearchType>(),
                Arg.Any<SeekerSearchReason>(),
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                Arg.Any<SeekerContentKind?>());
        (await _fixture.EventsContext.SearchQueue.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_ReplacementQueue_SkipsDisabledInstanceThenSearchesEnabledItemOnNextRun()
    {
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        ArrInstance disabledInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext, enabled: false);
        ArrInstance enabledInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext, "http://radarr2:7878");

        _fixture.EventsContext.SearchQueue.AddRange(
            new SearchQueueItem
            {
                ArrInstanceId = disabledInstance.Id,
                ItemId = 41,
                Title = "Disabled Movie",
                CreatedAt = DateTime.UtcNow.AddSeconds(-1)
            },
            new SearchQueueItem
            {
                ArrInstanceId = enabledInstance.Id,
                ItemId = 42,
                Title = "Enabled Movie",
                CreatedAt = DateTime.UtcNow
            });
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);
        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        await sut.ExecuteAsync();

        await mockArrClient.DidNotReceive().SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
        (await _fixture.EventsContext.SearchQueue.CountAsync()).ShouldBe(1);

        await sut.ExecuteAsync();

        await mockArrClient.Received(1).SearchItemAsync(
            Arg.Is<ArrInstance>(a => a.Id == enabledInstance.Id), Arg.Any<SearchItem>());
        await mockArrClient.DidNotReceive().SearchItemAsync(
            Arg.Is<ArrInstance>(a => a.Id == disabledInstance.Id), Arg.Any<SearchItem>());
        (await _fixture.EventsContext.SearchQueue.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_ReplacementItem_EnabledInstanceWithDisabledSeekerConfig_StillSearches()
    {
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext, enabled: true);
        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = false
        });
        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = radarrInstance.Id,
            ItemId = 42,
            Title = "Enabled Movie",
            CreatedAt = DateTime.UtcNow
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);
        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        await CreateSut().ExecuteAsync();

        await mockArrClient.Received(1).SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());
        (await _fixture.EventsContext.SearchQueue.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_ReplacementQueue_DisabledInstance_DropsAllItsItemsInOneRun()
    {
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        ArrInstance disabledInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext, enabled: false);
        ArrInstance enabledInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext, "http://radarr2:7878");

        _fixture.EventsContext.SearchQueue.AddRange(
            new SearchQueueItem
            {
                ArrInstanceId = disabledInstance.Id,
                ItemId = 41,
                Title = "Disabled Movie 1",
                CreatedAt = DateTime.UtcNow.AddSeconds(-3)
            },
            new SearchQueueItem
            {
                ArrInstanceId = disabledInstance.Id,
                ItemId = 42,
                Title = "Disabled Movie 2",
                CreatedAt = DateTime.UtcNow.AddSeconds(-2)
            },
            new SearchQueueItem
            {
                ArrInstanceId = disabledInstance.Id,
                ItemId = 43,
                Title = "Disabled Movie 3",
                CreatedAt = DateTime.UtcNow.AddSeconds(-1)
            },
            new SearchQueueItem
            {
                ArrInstanceId = disabledInstance.Id,
                ItemId = 45,
                Title = "Disabled Dry Run Movie",
                IsDryRun = true,
                CreatedAt = DateTime.UtcNow.AddSeconds(-1)
            },
            new SearchQueueItem
            {
                ArrInstanceId = enabledInstance.Id,
                ItemId = 44,
                Title = "Enabled Movie",
                CreatedAt = DateTime.UtcNow
            });
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        await CreateSut().ExecuteAsync();

        List<SearchQueueItem> remaining = await _fixture.EventsContext.SearchQueue.AsNoTracking().ToListAsync();
        remaining.Select(q => q.ItemId).ShouldBe([44, 45], ignoreOrder: true);
        await mockArrClient.DidNotReceive().SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_ReplacementConnectionFailure_KeepsAndMovesRow()
    {
        DateTimeOffset now = _fixture.TimeProvider.GetUtcNow();
        (_, IArrClient mockArrClient) = await ArrangeReplacementQueueAsync(new SearchQueueItem
        {
            ItemId = 42,
            Title = "Offline Movie",
            CreatedAt = now.AddMinutes(-10)
        });

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .ThrowsAsync(new HttpRequestException("Connection refused"));

        await CreateSut().ExecuteAsync();

        SearchQueueItem remaining = await _fixture.EventsContext.SearchQueue.AsNoTracking().SingleAsync();
        remaining.CreatedAt.ShouldBe(now);
        _logger.HasLogContaining(LogLevel.Warning,
            "Replacement search for 'Offline Movie' on Test Radarr failed, stays queued").ShouldBeTrue();
        await _fixture.EventPublisher.DidNotReceive()
            .PublishSearchTriggered(
                Arg.Any<string>(),
                Arg.Any<SeekerSearchType>(),
                Arg.Any<SeekerSearchReason>(),
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                Arg.Any<SeekerContentKind?>(),
                Arg.Any<bool>());
    }

    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task ExecuteAsync_ReplacementTemporaryHttpError_KeepsRow(HttpStatusCode statusCode)
    {
        DateTimeOffset now = _fixture.TimeProvider.GetUtcNow();
        (_, IArrClient mockArrClient) = await ArrangeReplacementQueueAsync(new SearchQueueItem
        {
            ItemId = 42,
            Title = "Unavailable Movie",
            CreatedAt = now.AddMinutes(-10)
        });

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .ThrowsAsync(new HttpRequestException("Temporary error", null, statusCode));

        await CreateSut().ExecuteAsync();

        SearchQueueItem remaining = await _fixture.EventsContext.SearchQueue.AsNoTracking().SingleAsync();
        remaining.CreatedAt.ShouldBe(now);
        _logger.HasLogContaining(LogLevel.Warning,
            "Replacement search for 'Unavailable Movie' on Test Radarr failed, stays queued").ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_ReplacementTimeout_KeepsRow()
    {
        DateTimeOffset now = _fixture.TimeProvider.GetUtcNow();
        (_, IArrClient mockArrClient) = await ArrangeReplacementQueueAsync(new SearchQueueItem
        {
            ItemId = 42,
            Title = "Slow Movie",
            CreatedAt = now.AddMinutes(-10)
        });

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .ThrowsAsync(new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout",
                new TimeoutException()));

        await CreateSut().ExecuteAsync();

        SearchQueueItem remaining = await _fixture.EventsContext.SearchQueue.AsNoTracking().SingleAsync();
        remaining.CreatedAt.ShouldBe(now);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task ExecuteAsync_ReplacementClientError_DeletesRow(HttpStatusCode statusCode)
    {
        DateTimeOffset now = _fixture.TimeProvider.GetUtcNow();
        (_, IArrClient mockArrClient) = await ArrangeReplacementQueueAsync(new SearchQueueItem
        {
            ItemId = 42,
            Title = "Rejected Movie",
            CreatedAt = now.AddMinutes(-10)
        });

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .ThrowsAsync(new HttpRequestException("Rejected", null, statusCode));

        await CreateSut().ExecuteAsync();

        (await _fixture.EventsContext.SearchQueue.CountAsync()).ShouldBe(0);
        _logger.HasLogContaining(LogLevel.Error,
            "Failed to process replacement search for 'Rejected Movie' on Test Radarr").ShouldBeTrue();
        _logger.HasNoLogContaining(LogLevel.Warning, "stays queued").ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_ReplacementUnreadableReply_DeletesRow()
    {
        (_, IArrClient mockArrClient) = await ArrangeReplacementQueueAsync(new SearchQueueItem
        {
            ItemId = 42,
            Title = "Unreadable Movie",
            CreatedAt = _fixture.TimeProvider.GetUtcNow().AddMinutes(-10)
        });

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .ThrowsAsync(new JsonException("not JSON"));

        await CreateSut().ExecuteAsync();

        (await _fixture.EventsContext.SearchQueue.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_ReplacementPublishFailure_DeletesRow()
    {
        DateTimeOffset now = _fixture.TimeProvider.GetUtcNow();
        (_, IArrClient mockArrClient) = await ArrangeReplacementQueueAsync(new SearchQueueItem
        {
            ItemId = 42,
            Title = "Publish Fails Movie",
            CreatedAt = now.AddMinutes(-10)
        });

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);
        _fixture.EventPublisher
            .When(publisher => publisher.PublishSearchTriggered(
                Arg.Any<string>(),
                Arg.Any<SeekerSearchType>(),
                Arg.Any<SeekerSearchReason>(),
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                Arg.Any<SeekerContentKind?>(),
                Arg.Any<bool>()))
            .Do(_ => throw new InvalidOperationException("publish failed"));

        await CreateSut().ExecuteAsync();

        (await _fixture.EventsContext.SearchQueue.CountAsync()).ShouldBe(0);
        _logger.HasLogContaining(LogLevel.Error,
            "Failed to process replacement search for 'Publish Fails Movie' on Test Radarr").ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_ReplacementFailure_MovesKeptRowBehindSecondItem()
    {
        DateTimeOffset now = _fixture.TimeProvider.GetUtcNow();
        (_, IArrClient mockArrClient) = await ArrangeReplacementQueueAsync(
            new SearchQueueItem
            {
                ItemId = 1,
                Title = "Failing Movie",
                CreatedAt = now.AddMinutes(-10)
            },
            new SearchQueueItem
            {
                ItemId = 2,
                Title = "Second Movie",
                CreatedAt = now.AddMinutes(-5)
            });

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .ThrowsAsync(new HttpRequestException("Service unavailable", null, HttpStatusCode.ServiceUnavailable));

        SeekerJob sut = CreateSut();

        await sut.ExecuteAsync();

        await mockArrClient.Received(1).SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Is<SearchItem>(item => item.Id == 1));
        List<SearchQueueItem> kept = await _fixture.EventsContext.SearchQueue.AsNoTracking().ToListAsync();
        kept.Single(item => item.ItemId == 1).CreatedAt.ShouldBe(now);
        kept.Single(item => item.ItemId == 2).CreatedAt.ShouldBe(now.AddMinutes(-5));

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);

        await sut.ExecuteAsync();

        await mockArrClient.Received(1).SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Is<SearchItem>(item => item.Id == 1));
        await mockArrClient.Received(1).SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Is<SearchItem>(item => item.Id == 2));
        List<SearchQueueItem> remaining = await _fixture.EventsContext.SearchQueue.AsNoTracking().ToListAsync();
        remaining.ShouldHaveSingleItem().ItemId.ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_ReplacementFailure_KeepsAllDuplicateRowsAndMovesThem()
    {
        DateTimeOffset now = _fixture.TimeProvider.GetUtcNow();
        (_, IArrClient mockArrClient) = await ArrangeReplacementQueueAsync(
            new SearchQueueItem
            {
                ItemId = 1,
                Title = "Duplicate Movie",
                CreatedAt = now.AddMinutes(-10)
            },
            new SearchQueueItem
            {
                ItemId = 1,
                Title = "Duplicate Movie",
                CreatedAt = now.AddMinutes(-9)
            },
            new SearchQueueItem
            {
                ItemId = 1,
                Title = "Duplicate Movie",
                CreatedAt = now.AddMinutes(-8)
            },
            new SearchQueueItem
            {
                ItemId = 2,
                Title = "Second Movie",
                CreatedAt = now.AddMinutes(-5)
            });

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .ThrowsAsync(new HttpRequestException("Service unavailable", null, HttpStatusCode.ServiceUnavailable));

        SeekerJob sut = CreateSut();

        await sut.ExecuteAsync();

        await mockArrClient.Received(1).SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Is<SearchItem>(item => item.Id == 1));
        List<SearchQueueItem> kept = await _fixture.EventsContext.SearchQueue.AsNoTracking().ToListAsync();
        kept.Count.ShouldBe(4);
        kept.Where(item => item.ItemId == 1).Select(item => item.CreatedAt).ShouldAllBe(createdAt => createdAt == now);
        kept.Single(item => item.ItemId == 2).CreatedAt.ShouldBe(now.AddMinutes(-5));

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);

        await sut.ExecuteAsync();

        await mockArrClient.Received(1).SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Is<SearchItem>(item => item.Id == 2));
        List<SearchQueueItem> remaining = await _fixture.EventsContext.SearchQueue.AsNoTracking().ToListAsync();
        remaining.Count.ShouldBe(3);
        remaining.ShouldAllBe(item => item.ItemId == 1 && item.CreatedAt == now);
    }

    [Fact]
    public async Task ExecuteAsync_ReplacementFailure_ContinuesWithProactiveSearch()
    {
        IArrClient mockArrClient = await ArrangeRadarrProactiveSearchAsync(new TimeOnly(1, 0), new TimeOnly(2, 0));
        ArrInstance radarrInstance = await _fixture.DataContext.ArrInstances.FirstAsync();

        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = radarrInstance.Id,
            ItemId = 42,
            Title = "Failing Replacement",
            CreatedAt = _fixture.TimeProvider.GetUtcNow().AddMinutes(-1)
        });
        await _fixture.EventsContext.SaveChangesAsync();

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Is<SearchItem>(item => item.Id == 42))
            .ThrowsAsync(new HttpRequestException("Service unavailable", null, HttpStatusCode.ServiceUnavailable));

        await CreateSut().ExecuteAsync();

        await mockArrClient.Received(1).SearchItemAsync(radarrInstance, Arg.Is<SearchItem>(item => item.Id == 42));
        await mockArrClient.Received(1).SearchItemAsync(radarrInstance, Arg.Is<SearchItem>(item => item.Id == 1));
        await _fixture.EventPublisher.Received(1)
            .PublishSearchTriggered(
                "Movie",
                SeekerSearchType.Proactive,
                Arg.Any<SeekerSearchReason>(),
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                Arg.Any<SeekerContentKind?>());
        (await _fixture.EventsContext.SearchQueue.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_ReplacementSuccess_DoesNotRunProactiveSearch()
    {
        IArrClient mockArrClient = await ArrangeRadarrProactiveSearchAsync(new TimeOnly(1, 0), new TimeOnly(2, 0));
        ArrInstance radarrInstance = await _fixture.DataContext.ArrInstances.FirstAsync();

        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = radarrInstance.Id,
            ItemId = 42,
            Title = "Replacement Movie",
            CreatedAt = _fixture.TimeProvider.GetUtcNow().AddMinutes(-1)
        });
        await _fixture.EventsContext.SaveChangesAsync();

        await CreateSut().ExecuteAsync();

        await mockArrClient.Received(1).SearchItemAsync(radarrInstance, Arg.Is<SearchItem>(item => item.Id == 42));
        await mockArrClient.DidNotReceive().SearchItemAsync(radarrInstance, Arg.Is<SearchItem>(item => item.Id == 1));
        await _fixture.EventPublisher.Received(1)
            .PublishSearchTriggered(
                "Replacement Movie",
                SeekerSearchType.Replacement,
                SeekerSearchReason.Replacement,
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                Arg.Any<SeekerContentKind?>());
        await _fixture.EventPublisher.DidNotReceive()
            .PublishSearchTriggered(
                Arg.Any<string>(),
                SeekerSearchType.Proactive,
                Arg.Any<SeekerSearchReason>(),
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                Arg.Any<SeekerContentKind?>());
        (await _fixture.EventsContext.SearchQueue.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_ReplacementFailureDuringQuietHours_SkipsProactiveSearch()
    {
        TimeZoneInfo previousZone = _fixture.TimeProvider.LocalTimeZone;
        _fixture.TimeProvider.SetLocalTimeZone(TimeZoneInfo.Utc);

        try
        {
            IArrClient mockArrClient = await ArrangeRadarrProactiveSearchAsync(new TimeOnly(23, 0), new TimeOnly(1, 0));
            ArrInstance radarrInstance = await _fixture.DataContext.ArrInstances.FirstAsync();

            _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
            {
                ArrInstanceId = radarrInstance.Id,
                ItemId = 42,
                Title = "Quiet Replacement",
                CreatedAt = _fixture.TimeProvider.GetUtcNow().AddMinutes(-1)
            });
            await _fixture.EventsContext.SaveChangesAsync();

            mockArrClient
                .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Is<SearchItem>(item => item.Id == 42))
                .ThrowsAsync(new HttpRequestException("Service unavailable", null, HttpStatusCode.ServiceUnavailable));

            await CreateSut().ExecuteAsync();

            await mockArrClient.Received(1).SearchItemAsync(radarrInstance, Arg.Is<SearchItem>(item => item.Id == 42));
            await mockArrClient.DidNotReceive().SearchItemAsync(radarrInstance, Arg.Is<SearchItem>(item => item.Id == 1));
            (await _fixture.EventsContext.SearchQueue.CountAsync()).ShouldBe(1);
        }
        finally
        {
            _fixture.TimeProvider.SetLocalTimeZone(previousZone);
        }
    }

    [Fact]
    public async Task ExecuteAsync_ReplacementFailureThenLaterSuccess_DeletesRow()
    {
        DateTimeOffset now = _fixture.TimeProvider.GetUtcNow();
        (_, IArrClient mockArrClient) = await ArrangeReplacementQueueAsync(new SearchQueueItem
        {
            ItemId = 42,
            Title = "Recovered Movie",
            CreatedAt = now.AddMinutes(-10)
        });

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .ThrowsAsync(new HttpRequestException("Service unavailable", null, HttpStatusCode.ServiceUnavailable));

        SeekerJob sut = CreateSut();

        await sut.ExecuteAsync();

        (await _fixture.EventsContext.SearchQueue.AsNoTracking().SingleAsync()).CreatedAt.ShouldBe(now);

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);

        await sut.ExecuteAsync();

        (await _fixture.EventsContext.SearchQueue.CountAsync()).ShouldBe(0);
        await _fixture.EventPublisher.Received(1)
            .PublishSearchTriggered(
                "Recovered Movie",
                SeekerSearchType.Replacement,
                SeekerSearchReason.Replacement,
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                Arg.Any<SeekerContentKind?>());
    }

    [Fact]
    public async Task ExecuteAsync_DryRunReplacementFailure_KeepsAndMovesRow()
    {
        _dryRunInterceptor.IsDryRunEnabled().Returns(true);
        DateTimeOffset now = _fixture.TimeProvider.GetUtcNow();
        (_, IArrClient mockArrClient) = await ArrangeReplacementQueueAsync(new SearchQueueItem
        {
            ItemId = 42,
            Title = "Dry Run Movie",
            IsDryRun = true,
            CreatedAt = now.AddMinutes(-10)
        });

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .ThrowsAsync(new HttpRequestException("Service unavailable", null, HttpStatusCode.ServiceUnavailable));

        await CreateSut().ExecuteAsync();

        SearchQueueItem remaining = await _fixture.EventsContext.SearchQueue.AsNoTracking().SingleAsync();
        remaining.IsDryRun.ShouldBeTrue();
        remaining.CreatedAt.ShouldBe(now);
        _logger.HasLogContaining(LogLevel.Warning,
            "Replacement search for 'Dry Run Movie' on Test Radarr failed, stays queued").ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_ReplacementTimeoutDuringShutdown_KeepsRow()
    {
        DateTimeOffset now = _fixture.TimeProvider.GetUtcNow();
        (_, IArrClient mockArrClient) = await ArrangeReplacementQueueAsync(new SearchQueueItem
        {
            ItemId = 42,
            Title = "Canceled Movie",
            CreatedAt = now.AddMinutes(-10)
        });
        using CancellationTokenSource cts = new();

        mockArrClient
            .When(client => client.SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>()))
            .Do(ci =>
            {
                cts.Cancel();
                throw new TaskCanceledException("timed out", new TimeoutException());
            });

        await Should.ThrowAsync<OperationCanceledException>(() => CreateSut().ExecuteAsync(cts.Token));

        (await _fixture.EventsContext.SearchQueue.CountAsync()).ShouldBe(1);
    }

    #endregion

    #region MinCycleTimeDays

    [Fact]
    public async Task ExecuteAsync_Radarr_CycleComplete_WaitsForMinCycleTime()
    {
        // Arrange — all items searched but MinCycleTimeDays has not elapsed
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();
        var now = _fixture.TimeProvider.GetUtcNow().UtcDateTime;

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId,
            MinCycleTimeDays = 7
        });

        // Cycle started 2 days ago — within the 7-day minimum
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 1,
            ItemType = InstanceType.Radarr,
            CycleId = currentCycleId,
            LastSearchedAt = now.AddDays(-2),
            ItemTitle = "Movie 1"
        });
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 2,
            ItemType = InstanceType.Radarr,
            CycleId = currentCycleId,
            LastSearchedAt = now.AddDays(-1),
            ItemTitle = "Movie 2"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, Tags = [] }
            ]);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — no search triggered, cycle not reset
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        var instanceConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .FirstAsync(s => s.ArrInstanceId == radarrInstance.Id);
        instanceConfig.CurrentCycleId.ShouldBe(currentCycleId);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_CycleComplete_RestartsAfterMinCycleTimeElapsed()
    {
        // Arrange — all items searched and MinCycleTimeDays has elapsed
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();
        var now = _fixture.TimeProvider.GetUtcNow().UtcDateTime;

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId,
            MinCycleTimeDays = 7
        });

        // Cycle started 10 days ago — beyond the 7-day minimum
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 1,
            ItemType = InstanceType.Radarr,
            CycleId = currentCycleId,
            LastSearchedAt = now.AddDays(-10),
            ItemTitle = "Movie 1"
        });
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 2,
            ItemType = InstanceType.Radarr,
            CycleId = currentCycleId,
            LastSearchedAt = now.AddDays(-8),
            ItemTitle = "Movie 2"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — search was triggered, cycle was reset
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        var instanceConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .FirstAsync(s => s.ArrInstanceId == radarrInstance.Id);
        instanceConfig.CurrentCycleId.ShouldNotBe(currentCycleId);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_AfterCycleReset_SearchesAgainWithinMinCycleTime()
    {
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        Guid resetCycleId = Guid.NewGuid();
        Guid newCycleId = Guid.NewGuid();
        DateTimeOffset now = _fixture.TimeProvider.GetUtcNow();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = newCycleId,
            MinCycleTimeDays = 7
        });

        // The state SeekerCycleController.ResetCycle leaves behind: both movies searched a day ago in the reset cycle.
        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = resetCycleId,
            ArrInstanceId = radarrInstance.Id,
            StartedAt = now.AddDays(-2),
            CompletedAt = now.AddMinutes(-1),
            CompletionReason = SeekerCycleCompletionReason.Reset,
            EligibleAtStart = 2,
            EligibleNow = 2,
            SearchedUnits = 2,
        });
        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = newCycleId,
            ArrInstanceId = radarrInstance.Id,
            StartedAt = now.AddMinutes(-1),
            EligibleAtStart = 2,
            EligibleNow = 2,
            RemainingUnits = 2,
        });
        foreach (int movieId in new[] { 1, 2 })
        {
            _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
            {
                ArrInstanceId = radarrInstance.Id,
                ExternalItemId = movieId,
                ItemType = InstanceType.Radarr,
                CycleId = resetCycleId,
                LastSearchedAt = now.AddDays(-1),
                ItemTitle = $"Movie {movieId}"
            });
        }
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        List<SearchableMovie> movies =
        [
            new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] },
            new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, Tags = [] }
        ];
        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>(movies));
        StubRadarrWanted(radarrInstance, movies);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);
        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        await CreateSut().ExecuteAsync();

        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        SeekerInstanceConfig instanceConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .FirstAsync(s => s.ArrInstanceId == radarrInstance.Id);
        instanceConfig.CurrentCycleId.ShouldBe(newCycleId);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_HoldsCycleLockWhileProcessingInstance()
    {
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = Guid.NewGuid(),
            MinCycleTimeDays = 0
        });
        await _fixture.DataContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);
        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        bool lockFreeDuringRun = true;
        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                lockFreeDuringRun = _cycleLock.TryEnter(radarrInstance.Id);
                return ToAsyncEnumerable<SearchableMovie>([]);
            });

        await CreateSut().ExecuteAsync();

        lockFreeDuringRun.ShouldBeFalse();
        _cycleLock.TryEnter(radarrInstance.Id).ShouldBeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_CycleResetWhileWaitingForLock_KeepsResetCycle()
    {
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        Guid runCycleId = Guid.NewGuid();
        Guid resetCycleId = Guid.NewGuid();
        DateTimeOffset now = _fixture.TimeProvider.GetUtcNow();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = runCycleId,
            MinCycleTimeDays = 0
        });

        // Every movie is already searched, so a run on this cycle would complete it.
        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = runCycleId,
            ArrInstanceId = radarrInstance.Id,
            StartedAt = now.AddDays(-2),
            EligibleAtStart = 2,
            EligibleNow = 2,
            SearchedUnits = 2,
        });
        foreach (int movieId in new[] { 1, 2 })
        {
            _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
            {
                ArrInstanceId = radarrInstance.Id,
                ExternalItemId = movieId,
                ItemType = InstanceType.Radarr,
                CycleId = runCycleId,
                LastSearchedAt = now.AddDays(-1),
                ItemTitle = $"Movie {movieId}"
            });
        }
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        List<SearchableMovie> movies =
        [
            new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] },
            new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, Tags = [] }
        ];
        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(_ => ToAsyncEnumerable(movies));
        StubRadarrWanted(radarrInstance, movies);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);
        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        TaskCompletionSource jobStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _dryRunInterceptor.IsDryRunEnabled().Returns(_ =>
        {
            jobStarted.TrySetResult();
            return false;
        });

        _cycleLock.TryEnter(radarrInstance.Id).ShouldBeTrue();
        Task jobTask = CreateSut().ExecuteAsync();

        // Nothing observable marks the job as parked on the lock, so give it time to load its configs.
        await jobStarted.Task;
        await Task.Delay(250);
        jobTask.IsCompleted.ShouldBeFalse();

        await _fixture.EventsContext.SeekerCycles
            .Where(c => c.Id == runCycleId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(c => c.CompletedAt, now)
                .SetProperty(c => c.CompletionReason, SeekerCycleCompletionReason.Reset));
        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = resetCycleId,
            ArrInstanceId = radarrInstance.Id,
            StartedAt = now,
            EligibleAtStart = 2,
            EligibleNow = 2,
            RemainingUnits = 2,
        });
        await _fixture.EventsContext.SaveChangesAsync();
        await _fixture.DataContext.SeekerInstanceConfigs
            .Where(s => s.ArrInstanceId == radarrInstance.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.CurrentCycleId, resetCycleId));

        _cycleLock.Release(radarrInstance.Id);
        await jobTask;

        SeekerCycle runCycle = await _fixture.EventsContext.SeekerCycles
            .AsNoTracking()
            .FirstAsync(c => c.Id == runCycleId);
        runCycle.CompletionReason.ShouldBe(SeekerCycleCompletionReason.Reset);

        SeekerInstanceConfig instanceConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .AsNoTracking()
            .FirstAsync(s => s.ArrInstanceId == radarrInstance.Id);
        instanceConfig.CurrentCycleId.ShouldBe(resetCycleId);

        SeekerCycle resetCycle = await _fixture.EventsContext.SeekerCycles
            .AsNoTracking()
            .FirstAsync(c => c.Id == resetCycleId);
        resetCycle.CompletedAt.ShouldBeNull();
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_CycleComplete_NoCycleHistory_StartsNewCycle()
    {
        // Arrange — cycle complete but no history (cycleStartedAt is null), should not block
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId,
            MinCycleTimeDays = 30
        });

        // History uses a DIFFERENT CycleId — current cycle has no history entries
        var oldCycleId = Guid.NewGuid();
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 1,
            ItemType = InstanceType.Radarr,
            CycleId = oldCycleId,
            LastSearchedAt = DateTime.UtcNow.AddDays(-60),
            ItemTitle = "Movie 1"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — search was triggered (item not in current cycle, so it's selected directly)
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_CycleComplete_WaitsForMinCycleTime()
    {
        // Arrange — all series seasons searched but MinCycleTimeDays not elapsed
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();
        var now = _fixture.TimeProvider.GetUtcNow().UtcDateTime;

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId,
            MinCycleTimeDays = 7
        });

        // Series history — season already searched in current cycle (started 2 days ago)
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = sonarrInstance.Id,
            ExternalItemId = 10,
            ItemType = InstanceType.Sonarr,
            SeasonNumber = 1,
            CycleId = currentCycleId,
            LastSearchedAt = now.AddDays(-2),
            ItemTitle = "Test Series"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 5 } }
            ]));

        var pastDate = now.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 100, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, HasFile = false, AirDateUtc = pastDate }
        ]);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — no search triggered, cycle not reset
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(sonarrInstance, Arg.Any<SearchItem>());

        var instanceConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .FirstAsync(s => s.ArrInstanceId == sonarrInstance.Id);
        instanceConfig.CurrentCycleId.ShouldBe(currentCycleId);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_AfterCycleReset_SearchesAgainWithinMinCycleTime()
    {
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);
        Guid resetCycleId = Guid.NewGuid();
        Guid newCycleId = Guid.NewGuid();
        DateTimeOffset now = _fixture.TimeProvider.GetUtcNow();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = newCycleId,
            MinCycleTimeDays = 7
        });

        // The state SeekerCycleController.ResetCycle leaves behind: both seasons searched a day ago in the reset cycle.
        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = resetCycleId,
            ArrInstanceId = sonarrInstance.Id,
            StartedAt = now.AddDays(-2),
            CompletedAt = now.AddMinutes(-1),
            CompletionReason = SeekerCycleCompletionReason.Reset,
            EligibleAtStart = 2,
            EligibleNow = 2,
            SearchedUnits = 2,
        });
        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = newCycleId,
            ArrInstanceId = sonarrInstance.Id,
            StartedAt = now.AddMinutes(-1),
            EligibleAtStart = 2,
            EligibleNow = 2,
            RemainingUnits = 2,
        });
        foreach (int seasonNumber in new[] { 1, 2 })
        {
            _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
            {
                ArrInstanceId = sonarrInstance.Id,
                ExternalItemId = 10,
                ItemType = InstanceType.Sonarr,
                SeasonNumber = seasonNumber,
                CycleId = resetCycleId,
                LastSearchedAt = now.AddDays(-1),
                ItemTitle = "Test Series"
            });
        }
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 5 } }
            ]));

        DateTime pastDate = now.UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 101, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 2, Monitored = true, HasFile = false, AirDateUtc = pastDate },
            new SearchableEpisode { Id = 102, SeriesId = 10, SeasonNumber = 2, EpisodeNumber = 2, Monitored = true, HasFile = false, AirDateUtc = pastDate }
        ]);

        mockArrClient
            .SearchItemAsync(sonarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);
        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        await CreateSut().ExecuteAsync();

        await mockArrClient.Received(1)
            .SearchItemAsync(sonarrInstance, Arg.Any<SearchItem>());

        SeekerInstanceConfig instanceConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .FirstAsync(s => s.ArrInstanceId == sonarrInstance.Id);
        instanceConfig.CurrentCycleId.ShouldBe(newCycleId);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_CycleComplete_RestartsAfterMinCycleTimeElapsed()
    {
        // Arrange — all series seasons searched and MinCycleTimeDays has elapsed
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();
        var now = _fixture.TimeProvider.GetUtcNow().UtcDateTime;

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId,
            MinCycleTimeDays = 7
        });

        // Series history — season already searched in current cycle (started 10 days ago)
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = sonarrInstance.Id,
            ExternalItemId = 10,
            ItemType = InstanceType.Sonarr,
            SeasonNumber = 1,
            CycleId = currentCycleId,
            LastSearchedAt = now.AddDays(-10),
            ItemTitle = "Test Series"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 5 } }
            ]));

        var pastDate = now.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 100, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, HasFile = false, AirDateUtc = pastDate }
        ]);

        mockArrClient
            .SearchItemAsync(sonarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — search was triggered, cycle was reset
        await mockArrClient.Received(1)
            .SearchItemAsync(sonarrInstance, Arg.Any<SearchItem>());

        var instanceConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .FirstAsync(s => s.ArrInstanceId == sonarrInstance.Id);
        instanceConfig.CurrentCycleId.ShouldNotBe(currentCycleId);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_RolloverLeavesOnlyQueuedSeason_SearchesNothing()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);
        Guid currentCycleId = Guid.NewGuid();
        DateTime now = _fixture.TimeProvider.GetUtcNow().UtcDateTime;

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId,
            MinCycleTimeDays = 7
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = sonarrInstance.Id,
            ExternalItemId = 10,
            ItemType = InstanceType.Sonarr,
            SeasonNumber = 1,
            EpisodeId = 500,
            CycleId = currentCycleId,
            LastSearchedAt = now.AddDays(-10),
            ItemTitle = "Anime Series S01E05",
        });
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        QueueRecord[] queuedRecords =
        [
            new() { Id = 1, Title = "Anime Episode", DownloadId = "hash1", Protocol = "torrent", SizeLeft = 1000, SeriesId = 10, SeasonNumber = 1, EpisodeId = 501, TrackedDownloadState = "downloading" }
        ];
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(queuedRecords.ToList());

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Anime Series", Status = "continuing", Monitored = true, Tags = [], SeriesType = "anime" }
            ]));

        DateTime pastDate = now.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 500, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 5, Monitored = true, AirDateUtc = pastDate, HasFile = false },
            new SearchableEpisode { Id = 501, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 6, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        _sonarrClient
            .GetEpisodesAsync(Arg.Is<ArrInstance>(a => a.Id == sonarrInstance.Id), 10, Arg.Any<CancellationToken>())
            .Returns(
            [
                new SearchableEpisode { Id = 500, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 5, AirDateUtc = pastDate, HasFile = false },
                new SearchableEpisode { Id = 501, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 6, AirDateUtc = pastDate, HasFile = false }
            ]);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());

        _logger.HasNoLogContaining(LogLevel.Error, "Failed to process").ShouldBeTrue();

        SeekerInstanceConfig instanceConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .FirstAsync(s => s.ArrInstanceId == sonarrInstance.Id);
        instanceConfig.CurrentCycleId.ShouldNotBe(currentCycleId);
    }

    [Fact]
    public async Task ExecuteAsync_RoundRobin_SkipsInstanceWaitingForMinCycleTime()
    {
        // Arrange — two Radarr instances: one waiting for MinCycleTimeDays, the other has work to do.
        // Round-robin tries instances in order of oldest LastProcessedAt.
        // Instance A (oldest) is cycle-complete and waiting — no search triggered, moves to instance B.
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        config.UseRoundRobin = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var now = _fixture.TimeProvider.GetUtcNow().UtcDateTime;

        // Instance A: cycle complete, waiting for MinCycleTimeDays (oldest LastProcessedAt — tried first)
        var instanceA = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext, "http://radarr-a:7878");
        var cycleIdA = Guid.NewGuid();
        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = instanceA.Id,
            ArrInstance = instanceA,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = cycleIdA,
            MinCycleTimeDays = 30,
            LastProcessedAt = now.AddDays(-5) // Oldest — round-robin tries this first
        });
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = instanceA.Id,
            ExternalItemId = 1,
            ItemType = InstanceType.Radarr,
            CycleId = cycleIdA,
            LastSearchedAt = now.AddDays(-2), // Cycle started 2 days ago, MinCycleTimeDays=30
            ItemTitle = "Movie A"
        });

        // Instance B: has work to do (newer LastProcessedAt)
        var instanceB = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext, "http://radarr-b:7878");
        var cycleIdB = Guid.NewGuid();
        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = instanceB.Id,
            ArrInstance = instanceB,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = cycleIdB,
            MinCycleTimeDays = 5,
            LastProcessedAt = now.AddDays(-1)
        });
        // No history for instance B — it hasn't searched anything yet

        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        // Instance A: return the movie that was already searched in its cycle
        _radarrClient
            .StreamAllMoviesAsync(instanceA, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie A", Status = "released", Monitored = true, Tags = [] }
            ]));
        StubRadarrWanted(instanceA, [
                new SearchableMovie { Id = 1, Title = "Movie A", Status = "released", Monitored = true, Tags = [] }
            ]);

        _radarrClient
            .StreamAllMoviesAsync(instanceB, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 10, Title = "Movie B", Status = "released", Monitored = true, Tags = [] }
            ]));
        StubRadarrWanted(instanceB, [
                new SearchableMovie { Id = 10, Title = "Movie B", Status = "released", Monitored = true, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — Instance A was checked (library fetched) but no search triggered
        _radarrClient.Received(1)
            .StreamAllMoviesAsync(instanceA, Arg.Any<CancellationToken>());
        // Instance B was processed and searched
        _radarrClient.Received(1)
            .StreamAllMoviesAsync(instanceB, Arg.Any<CancellationToken>());
        // Search was only triggered for instance B, not instance A
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(instanceA, Arg.Any<SearchItem>());
        await mockArrClient.Received(1)
            .SearchItemAsync(instanceB, Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_NewItemAdded_SearchedDespiteCycleComplete()
    {
        // Arrange — cycle was complete (2 items searched), but a new item was added to the library.
        // The new item should be searched immediately without waiting for MinCycleTimeDays.
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();
        var now = _fixture.TimeProvider.GetUtcNow().UtcDateTime;

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId,
            MinCycleTimeDays = 30
        });

        // History: 2 items searched in current cycle
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 1,
            ItemType = InstanceType.Radarr,
            CycleId = currentCycleId,
            LastSearchedAt = now.AddDays(-2),
            ItemTitle = "Movie 1"
        });
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 2,
            ItemType = InstanceType.Radarr,
            CycleId = currentCycleId,
            LastSearchedAt = now.AddDays(-1),
            ItemTitle = "Movie 2"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        // Library now has 3 items — the 3rd was newly added
        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Movie 3 (New)", Status = "released", Monitored = true, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Movie 3 (New)", Status = "released", Monitored = true, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — search was triggered for the new item (cycle is NOT considered complete)
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        // Cycle ID should NOT have changed (cycle is not complete — there's still a new item)
        var instanceConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .FirstAsync(s => s.ArrInstanceId == radarrInstance.Id);
        instanceConfig.CurrentCycleId.ShouldBe(currentCycleId);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_ItemSwapped_SearchesNewItem()
    {
        // Arrange — cycle was complete (2 items searched), but one item was removed and a new one added.
        // Total count is the same, but the library has changed. The new item should be searched.
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();
        var now = _fixture.TimeProvider.GetUtcNow().UtcDateTime;

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId,
            MinCycleTimeDays = 30
        });

        // History: items 1 and 2 were searched
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 1,
            ItemType = InstanceType.Radarr,
            CycleId = currentCycleId,
            LastSearchedAt = now.AddDays(-2),
            ItemTitle = "Movie 1"
        });
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 2,
            ItemType = InstanceType.Radarr,
            CycleId = currentCycleId,
            LastSearchedAt = now.AddDays(-1),
            ItemTitle = "Movie 2 (Removed)"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        // Library: item 2 was removed, item 3 was added (same total count of 2)
        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Movie 3 (New)", Status = "released", Monitored = true, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Movie 3 (New)", Status = "released", Monitored = true, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — search was triggered for the new item
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        // Cycle ID should NOT have changed (the new item hasn't been searched yet)
        var instanceConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .FirstAsync(s => s.ArrInstanceId == radarrInstance.Id);
        instanceConfig.CurrentCycleId.ShouldBe(currentCycleId);
    }

    #endregion

    #region Funnel Counts

    private async Task<(ArrInstance Instance, IArrClient ArrClient)> SetupFunnelInstanceAsync(
        InstanceType type,
        Action<SeekerInstanceConfig>? configure = null)
    {
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;

        ArrInstance instance = type == InstanceType.Radarr
            ? TestDataContextFactory.AddRadarrInstance(_fixture.DataContext)
            : TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        SeekerInstanceConfig instanceConfig = new()
        {
            ArrInstanceId = instance.Id,
            ArrInstance = instance,
            Enabled = true,
        };
        configure?.Invoke(instanceConfig);
        _fixture.DataContext.SeekerInstanceConfigs.Add(instanceConfig);
        await _fixture.DataContext.SaveChangesAsync();

        IArrClient arrClient = Substitute.For<IArrClient>();
        arrClient.SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>()).Returns(100L);
        _fixture.ArrClientFactory.GetClient(type, Arg.Any<float>()).Returns(arrClient);
        _fixture.ArrQueueReader.ReadAllAsync(arrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>()).Returns([]);

        return (instance, arrClient);
    }

    private void StubFunnelMovies(ArrInstance instance, List<SearchableMovie> movies)
    {
        _radarrClient
            .StreamAllMoviesAsync(instance, Arg.Any<CancellationToken>())
            .Returns(_ => ToAsyncEnumerable(movies));
        StubRadarrWanted(instance, movies);
    }

    private void StubQueue(IArrClient arrClient, params QueueRecord[] records)
    {
        _fixture.ArrQueueReader
            .ReadAllAsync(arrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(records.ToList());
    }

    private static SearchableMovie ReleasedMovie(long id, bool monitored = true)
    {
        return new SearchableMovie { Id = id, Title = $"Movie {id}", Status = "released", Monitored = monitored, Tags = [] };
    }

    private async Task<SeekerCycle> GetCycleAsync(Guid arrInstanceId, bool isDryRun = false)
    {
        return await _fixture.EventsContext.SeekerCycles
            .AsNoTracking()
            .SingleAsync(c => c.ArrInstanceId == arrInstanceId && c.IsDryRun == isDryRun);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_RecordsFunnelCountsOnTheCurrentCycle()
    {
        // Arrange
        (ArrInstance radarrInstance, IArrClient arrClient) = await SetupFunnelInstanceAsync(InstanceType.Radarr);
        StubFunnelMovies(radarrInstance,
        [
            ReleasedMovie(1),
            ReleasedMovie(2),
            ReleasedMovie(3),
            ReleasedMovie(4, monitored: false),
            new SearchableMovie { Id = 5, Title = "Movie 5", Status = "announced", Monitored = true, Tags = [] },
        ]);
        StubQueue(arrClient, new QueueRecord { Id = 1, Title = "Movie 2 Download", DownloadId = "hash1", Protocol = "torrent", SizeLeft = 1000, MovieId = 2, TrackedDownloadState = "downloading" });
        _radarrClient
            .GetRecentlyGrabbedMovieIdsAsync(Arg.Any<ArrInstance>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<long> { 3 });

        // Act
        await CreateSut().ExecuteAsync();

        // Assert
        SeekerCycle cycle = await GetCycleAsync(radarrInstance.Id);
        cycle.LibraryItems.ShouldBe(5);
        cycle.ReleasedItems.ShouldBe(4);
        cycle.MonitoredItems.ShouldBe(3);
        cycle.TagFilteredItems.ShouldBe(3);
        cycle.QueuedUnits.ShouldBe(1);
        cycle.RecentlyGrabbedUnits.ShouldBe(1);
        cycle.FunnelCountedAt.ShouldBe(_fixture.TimeProvider.GetUtcNow());
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_RecordsFunnelCountsOnTheCurrentCycle()
    {
        // Arrange
        (ArrInstance sonarrInstance, IArrClient arrClient) = await SetupFunnelInstanceAsync(InstanceType.Sonarr,
            c => c.SonarrSearchMode = SonarrSearchMode.Season);
        _sonarrClient
            .StreamAllSeriesAsync(Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(_ => ToAsyncEnumerable<SearchableSeries>(
            [
                new SearchableSeries { Id = 10, Title = "Series 10", Status = "continuing", Monitored = true, Tags = [], SeriesType = "standard" },
                new SearchableSeries { Id = 11, Title = "Series 11", Status = "continuing", Monitored = false, Tags = [], SeriesType = "standard" },
                new SearchableSeries { Id = 12, Title = "Series 12", Status = "upcoming", Monitored = true, Tags = [], SeriesType = "standard" },
            ]));
        DateTimeOffset pastDate = _fixture.TimeProvider.GetUtcNow().AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 100, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate },
            new SearchableEpisode { Id = 101, SeriesId = 10, SeasonNumber = 2, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate },
        ]);
        StubQueue(arrClient, new QueueRecord { Id = 1, Title = "Season 1", DownloadId = "hash1", Protocol = "torrent", SizeLeft = 1000, SeriesId = 10, SeasonNumber = 1, TrackedDownloadState = "downloading" });

        // Act
        await CreateSut().ExecuteAsync();

        // Assert
        SeekerCycle cycle = await GetCycleAsync(sonarrInstance.Id);
        cycle.LibraryItems.ShouldBe(3);
        cycle.ReleasedItems.ShouldBe(2);
        cycle.MonitoredItems.ShouldBe(1);
        cycle.TagFilteredItems.ShouldBe(1);
        cycle.QueuedUnits.ShouldBe(1);
        cycle.RecentlyGrabbedUnits.ShouldBe(0);
        cycle.FunnelCountedAt.ShouldBe(_fixture.TimeProvider.GetUtcNow());
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_MovieQueuedAndRecentlyGrabbed_CountsAsQueuedOnly()
    {
        // Arrange
        (ArrInstance radarrInstance, IArrClient arrClient) = await SetupFunnelInstanceAsync(InstanceType.Radarr);
        StubFunnelMovies(radarrInstance, [ReleasedMovie(1), ReleasedMovie(2), ReleasedMovie(3), ReleasedMovie(4)]);
        StubQueue(arrClient,
            new QueueRecord { Id = 1, Title = "Movie 1 Download", DownloadId = "hash1", Protocol = "torrent", SizeLeft = 1000, MovieId = 1, TrackedDownloadState = "downloading" },
            new QueueRecord { Id = 2, Title = "Movie 3 Download", DownloadId = "hash2", Protocol = "torrent", SizeLeft = 1000, MovieId = 3, TrackedDownloadState = "importing" });
        _radarrClient
            .GetRecentlyGrabbedMovieIdsAsync(Arg.Any<ArrInstance>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<long> { 2, 3 });

        // Act
        await CreateSut().ExecuteAsync();

        // Assert
        SeekerCycle cycle = await GetCycleAsync(radarrInstance.Id);
        cycle.QueuedUnits.ShouldBe(2);
        cycle.RecentlyGrabbedUnits.ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_DryRun_RecordsFunnelCountsOnTheDryCycle()
    {
        // Arrange
        _dryRunInterceptor.IsDryRunEnabled().Returns(true);
        (ArrInstance radarrInstance, _) = await SetupFunnelInstanceAsync(InstanceType.Radarr);
        StubFunnelMovies(radarrInstance, [ReleasedMovie(1), ReleasedMovie(2, monitored: false)]);

        // Act
        await CreateSut().ExecuteAsync();

        // Assert
        SeekerCycle dryCycle = await GetCycleAsync(radarrInstance.Id, isDryRun: true);
        dryCycle.LibraryItems.ShouldBe(2);
        dryCycle.MonitoredItems.ShouldBe(1);
        dryCycle.FunnelCountedAt.ShouldNotBeNull();

        int liveCyclesWithFunnel = await _fixture.EventsContext.SeekerCycles
            .CountAsync(c => c.ArrInstanceId == radarrInstance.Id && !c.IsDryRun && c.FunnelCountedAt != null);
        liveCyclesWithFunnel.ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_CycleRollsOver_NewCycleCarriesTheFunnelCounts()
    {
        // Arrange: movies 1 and 2 were searched long ago, movie 3 sits in the queue
        Guid oldCycleId = Guid.NewGuid();
        (ArrInstance radarrInstance, IArrClient arrClient) = await SetupFunnelInstanceAsync(InstanceType.Radarr, c =>
        {
            c.MonitoredOnly = false;
            c.CurrentCycleId = oldCycleId;
        });
        DateTime now = _fixture.TimeProvider.GetUtcNow().UtcDateTime;
        foreach (long movieId in new long[] { 1, 2 })
        {
            _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
            {
                ArrInstanceId = radarrInstance.Id,
                ExternalItemId = movieId,
                ItemType = InstanceType.Radarr,
                CycleId = oldCycleId,
                LastSearchedAt = now.AddDays(-10),
                ItemTitle = $"Movie {movieId}",
            });
        }
        await _fixture.EventsContext.SaveChangesAsync();

        StubFunnelMovies(radarrInstance, [ReleasedMovie(1), ReleasedMovie(2), ReleasedMovie(3)]);
        StubQueue(arrClient, new QueueRecord { Id = 1, Title = "Movie 3 Download", DownloadId = "hash1", Protocol = "torrent", SizeLeft = 1000, MovieId = 3, TrackedDownloadState = "downloading" });

        // Act
        await CreateSut().ExecuteAsync();

        // Assert
        _fixture.DataContext.ChangeTracker.Clear();
        SeekerInstanceConfig instanceConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .FirstAsync(s => s.ArrInstanceId == radarrInstance.Id);
        instanceConfig.CurrentCycleId.ShouldNotBe(oldCycleId);

        SeekerCycle newCycle = await _fixture.EventsContext.SeekerCycles
            .AsNoTracking()
            .SingleAsync(c => c.Id == instanceConfig.CurrentCycleId);
        newCycle.LibraryItems.ShouldBe(3);
        newCycle.ReleasedItems.ShouldBe(3);
        newCycle.QueuedUnits.ShouldBe(1);
        newCycle.FunnelCountedAt.ShouldBe(_fixture.TimeProvider.GetUtcNow());
    }

    private void AddRestingMovieHistory(ArrInstance instance, long movieId, Guid cycleId, DateTimeOffset? lastMissAt = null)
    {
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = instance.Id,
            ExternalItemId = movieId,
            ItemType = InstanceType.Radarr,
            CycleId = cycleId,
            LastSearchedAt = _fixture.TimeProvider.GetUtcNow().AddDays(-2),
            ItemTitle = $"Movie {movieId}",
            ConsecutiveMisses = 3,
            LastMissAt = lastMissAt,
        });
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_RestingMovie_RecordsRestingUnitsOnTheCurrentCycle()
    {
        // Arrange
        (ArrInstance radarrInstance, _) = await SetupFunnelInstanceAsync(InstanceType.Radarr, c => c.RestUnitsEnabled = true);
        AddRestingMovieHistory(radarrInstance, 1, Guid.NewGuid());
        await _fixture.EventsContext.SaveChangesAsync();
        StubFunnelMovies(radarrInstance, [ReleasedMovie(1), ReleasedMovie(2), ReleasedMovie(3)]);

        // Act
        await CreateSut().ExecuteAsync();

        // Assert
        SeekerCycle cycle = await GetCycleAsync(radarrInstance.Id);
        cycle.RestingUnits.ShouldBe(1);
        cycle.QueuedUnits.ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_RetryFailedAfterTheRestEnded_SearchesTheMovieAgain()
    {
        // Arrange: failed retry two days ago, last miss past RestMaxDays
        (ArrInstance radarrInstance, IArrClient arrClient) = await SetupFunnelInstanceAsync(InstanceType.Radarr, c => c.RestUnitsEnabled = true);
        AddRestingMovieHistory(radarrInstance, 1, Guid.NewGuid(), _fixture.TimeProvider.GetUtcNow().AddDays(-40));
        await _fixture.EventsContext.SaveChangesAsync();
        StubFunnelMovies(radarrInstance, [ReleasedMovie(1)]);

        // Act
        await CreateSut().ExecuteAsync();

        // Assert
        await arrClient.Received(1).SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());
        SeekerCycle cycle = await GetCycleAsync(radarrInstance.Id);
        cycle.RestingUnits.ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_EveryUnsearchedUnitRests_TriggersNoSearch()
    {
        // Arrange: movie 1 was searched in the open cycle, movies 2 and 3 rest
        Guid currentCycleId = Guid.NewGuid();
        (ArrInstance radarrInstance, IArrClient arrClient) = await SetupFunnelInstanceAsync(InstanceType.Radarr, c =>
        {
            c.RestUnitsEnabled = true;
            c.CurrentCycleId = currentCycleId;
        });
        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = currentCycleId,
            ArrInstanceId = radarrInstance.Id,
            StartedAt = _fixture.TimeProvider.GetUtcNow().AddHours(-1),
            SearchedUnits = 1,
        });
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 1,
            ItemType = InstanceType.Radarr,
            CycleId = currentCycleId,
            LastSearchedAt = _fixture.TimeProvider.GetUtcNow().AddHours(-1),
            ItemTitle = "Movie 1",
        });
        AddRestingMovieHistory(radarrInstance, 2, Guid.NewGuid());
        AddRestingMovieHistory(radarrInstance, 3, Guid.NewGuid());
        await _fixture.EventsContext.SaveChangesAsync();
        StubFunnelMovies(radarrInstance, [ReleasedMovie(1), ReleasedMovie(2), ReleasedMovie(3)]);

        // Act
        await CreateSut().ExecuteAsync();

        // Assert
        await arrClient.DidNotReceive().SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_EveryUnitRestsAndMinCycleTimeNotElapsed_DoesNotRollTheCycle()
    {
        // Arrange
        (ArrInstance radarrInstance, IArrClient arrClient) = await SetupFunnelInstanceAsync(InstanceType.Radarr, c => c.RestUnitsEnabled = true);
        AddRestingMovieHistory(radarrInstance, 1, Guid.NewGuid());
        AddRestingMovieHistory(radarrInstance, 2, Guid.NewGuid());
        await _fixture.EventsContext.SaveChangesAsync();
        StubFunnelMovies(radarrInstance, [ReleasedMovie(1), ReleasedMovie(2)]);

        // Act
        await CreateSut().ExecuteAsync();

        // Assert
        await arrClient.DidNotReceive().SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());
        await _fixture.EventPublisher.DidNotReceive()
            .PublishSeekerCycleCompleted(Arg.Any<SeekerCycle>(), Arg.Any<string>());

        SeekerCycle cycle = await GetCycleAsync(radarrInstance.Id);
        cycle.RestingUnits.ShouldBe(2);
        cycle.CompletedAt.ShouldBeNull();
        (await _fixture.EventsContext.SeekerCycles.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_EveryUnitRestsAndMinCycleTimeElapsed_RollsTheCycleWithoutNotifying()
    {
        // Arrange
        Guid currentCycleId = Guid.NewGuid();
        (ArrInstance radarrInstance, IArrClient arrClient) = await SetupFunnelInstanceAsync(InstanceType.Radarr, c =>
        {
            c.RestUnitsEnabled = true;
            c.CurrentCycleId = currentCycleId;
        });
        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = currentCycleId,
            ArrInstanceId = radarrInstance.Id,
            StartedAt = _fixture.TimeProvider.GetUtcNow().AddDays(-8),
            SearchedUnits = 0,
        });
        AddRestingMovieHistory(radarrInstance, 1, Guid.NewGuid());
        AddRestingMovieHistory(radarrInstance, 2, Guid.NewGuid());
        await _fixture.EventsContext.SaveChangesAsync();
        StubFunnelMovies(radarrInstance, [ReleasedMovie(1), ReleasedMovie(2)]);

        // Act
        await CreateSut().ExecuteAsync();

        // Assert
        await arrClient.DidNotReceive().SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());
        await _fixture.EventPublisher.DidNotReceive()
            .PublishSeekerCycleCompleted(Arg.Any<SeekerCycle>(), Arg.Any<string>());

        SeekerCycle oldCycle = await _fixture.EventsContext.SeekerCycles
            .AsNoTracking()
            .SingleAsync(c => c.Id == currentCycleId);
        oldCycle.CompletedAt.ShouldNotBeNull();

        SeekerInstanceConfig instanceConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .AsNoTracking()
            .SingleAsync(c => c.ArrInstanceId == radarrInstance.Id);
        instanceConfig.CurrentCycleId.ShouldNotBe(currentCycleId);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_EveryUnitInQueueAndNoneWasSearched_KeepsTheCycleOpen()
    {
        // Arrange
        Guid currentCycleId = Guid.NewGuid();
        (ArrInstance radarrInstance, IArrClient arrClient) = await SetupFunnelInstanceAsync(InstanceType.Radarr, c =>
        {
            c.RestUnitsEnabled = true;
            c.CurrentCycleId = currentCycleId;
        });
        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = currentCycleId,
            ArrInstanceId = radarrInstance.Id,
            StartedAt = _fixture.TimeProvider.GetUtcNow().AddDays(-8),
            SearchedUnits = 0,
        });
        await _fixture.EventsContext.SaveChangesAsync();
        StubFunnelMovies(radarrInstance, [ReleasedMovie(1), ReleasedMovie(2)]);
        StubQueue(arrClient,
            new QueueRecord { Id = 1, Title = "Movie 1 Download", DownloadId = "hash1", Protocol = "torrent", SizeLeft = 1000, MovieId = 1, TrackedDownloadState = "downloading" },
            new QueueRecord { Id = 2, Title = "Movie 2 Download", DownloadId = "hash2", Protocol = "torrent", SizeLeft = 1000, MovieId = 2, TrackedDownloadState = "downloading" });

        // Act
        await CreateSut().ExecuteAsync();

        // Assert
        await arrClient.DidNotReceive().SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        SeekerCycle cycle = await GetCycleAsync(radarrInstance.Id);
        cycle.Id.ShouldBe(currentCycleId);
        cycle.CompletedAt.ShouldBeNull();
    }

    #endregion

    #region Post-Release Grace Period Tests

    [Fact]
    public async Task ExecuteAsync_Radarr_GracePeriod_ExcludesRecentlyReleasedMovies()
    {
        // Arrange — grace period of 6 hours, one movie released 2 hours ago (within grace), one released 10 hours ago (past grace)
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        config.PostReleaseGraceHours = 6;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        var now = _fixture.TimeProvider.GetUtcNow().UtcDateTime;
        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Recent Movie", Status = "released", Monitored = true, Tags = [], DigitalRelease = now.AddHours(-2) },
                new SearchableMovie { Id = 2, Title = "Old Movie", Status = "released", Monitored = true, Tags = [], DigitalRelease = now.AddHours(-10) }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Recent Movie", Status = "released", Monitored = true, Tags = [], DigitalRelease = now.AddHours(-2) },
                new SearchableMovie { Id = 2, Title = "Old Movie", Status = "released", Monitored = true, Tags = [], DigitalRelease = now.AddHours(-10) }
            ]);

        HashSet<SearchItem>? capturedSearchItems = null;
        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItems = [ci.ArgAt<SearchItem>(1)];
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — only movie 2 (past grace) should be searched
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        capturedSearchItems.ShouldNotBeNull();
        capturedSearchItems.ShouldHaveSingleItem();
        capturedSearchItems.ShouldContain(item => item.Id == 2);
        capturedSearchItems.ShouldNotContain(item => item.Id == 1);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_GracePeriodZero_DoesNotFilterMovies()
    {
        // Arrange — grace period of 0 (disabled)
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        config.PostReleaseGraceHours = 0;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        var now = _fixture.TimeProvider.GetUtcNow().UtcDateTime;
        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Just Released", Status = "released", Monitored = true, Tags = [], DigitalRelease = now.AddMinutes(-5) }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Just Released", Status = "released", Monitored = true, Tags = [], DigitalRelease = now.AddMinutes(-5) }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — movie should be searched (grace period disabled)
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_GracePeriod_NoReleaseDates_TreatsAsReleased()
    {
        // Arrange — movie with no release date info should not be filtered by grace period
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        config.PostReleaseGraceHours = 6;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "No Dates Movie", Status = "released", Monitored = true, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "No Dates Movie", Status = "released", Monitored = true, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — movie should be searched (no dates = treated as released)
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_GracePeriod_ExcludesRecentlyAiredEpisodes()
    {
        // Arrange — grace period of 6 hours, one episode aired 2 hours ago (within grace), one aired 10 hours ago (past grace)
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        config.PostReleaseGraceHours = 6;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            SonarrSearchMode = SonarrSearchMode.Season
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 8 } }
            ]));

        var now = _fixture.TimeProvider.GetUtcNow().UtcDateTime;
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 100, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = now.AddHours(-2), HasFile = false },
            new SearchableEpisode { Id = 101, SeriesId = 10, SeasonNumber = 2, EpisodeNumber = 1, Monitored = true, AirDateUtc = now.AddHours(-10), HasFile = false }
        ]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — only season 2 should be searched (season 1's episode is within grace period)
        await mockArrClient.Received(1)
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());

        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.Id.ShouldBe(2); // Season 2
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_GracePeriod_UsesReleaseDateFallbackOrder()
    {
        // Arrange — movie with only PhysicalRelease (no DigitalRelease), within grace period
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        config.PostReleaseGraceHours = 6;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        var now = _fixture.TimeProvider.GetUtcNow().UtcDateTime;
        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                // DigitalRelease is null, PhysicalRelease is 2h ago (within grace)
                new SearchableMovie { Id = 1, Title = "Physical Only", Status = "released", Monitored = true, Tags = [], PhysicalRelease = now.AddHours(-2) },
                // DigitalRelease is 10h ago (past grace), PhysicalRelease is 2h ago: DigitalRelease takes precedence
                new SearchableMovie { Id = 2, Title = "Digital First", Status = "released", Monitored = true, Tags = [], DigitalRelease = now.AddHours(-10), PhysicalRelease = now.AddHours(-2) }
            ]));
        StubRadarrWanted(radarrInstance, [
                // DigitalRelease is null, PhysicalRelease is 2h ago (within grace)
                new SearchableMovie { Id = 1, Title = "Physical Only", Status = "released", Monitored = true, Tags = [], PhysicalRelease = now.AddHours(-2) },
                // DigitalRelease is 10h ago (past grace), PhysicalRelease is 2h ago: DigitalRelease takes precedence
                new SearchableMovie { Id = 2, Title = "Digital First", Status = "released", Monitored = true, Tags = [], DigitalRelease = now.AddHours(-10), PhysicalRelease = now.AddHours(-2) }
            ]);

        HashSet<SearchItem>? capturedSearchItems = null;
        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItems = [ci.ArgAt<SearchItem>(1)];
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — movie 1 excluded (PhysicalRelease within grace), movie 2 included (DigitalRelease past grace)
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        capturedSearchItems.ShouldNotBeNull();
        capturedSearchItems.ShouldHaveSingleItem();
        capturedSearchItems.ShouldContain(item => item.Id == 2);
        capturedSearchItems.ShouldNotContain(item => item.Id == 1);
    }

    #endregion

    #region Radarr Proactive Search Filters — Additional

    [Fact]
    public async Task ExecuteAsync_Radarr_UseCustomFormatScore_ExcludesMoviesAboveCutoff()
    {
        // Arrange — UseCustomFormatScore enabled: only movies with CF score below cutoff should be searched
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = false,
            UseCustomFormatScore = true
        });

        // CF score entries: movie 2 is below cutoff, movie 3 meets cutoff
        _fixture.EventsContext.CustomFormatScoreEntries.Add(new CustomFormatScoreEntry
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 2,
            ItemType = InstanceType.Radarr,
            CurrentScore = 10,
            CutoffScore = 50,
            Title = "Below Cutoff"
        });
        _fixture.EventsContext.CustomFormatScoreEntries.Add(new CustomFormatScoreEntry
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 3,
            ItemType = InstanceType.Radarr,
            CurrentScore = 60,
            CutoffScore = 50,
            Title = "Above Cutoff"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        // No missing movies — only movies with files, to isolate CF score filtering
        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 2, Title = "Below Cutoff", Status = "released", Monitored = true, HasFile = true, MovieFile = new MovieFileInfo { Id = 200, QualityCutoffNotMet = false }, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Above Cutoff", Status = "released", Monitored = true, HasFile = true, MovieFile = new MovieFileInfo { Id = 300, QualityCutoffNotMet = false }, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 2, Title = "Below Cutoff", Status = "released", Monitored = true, HasFile = true, MovieFile = new MovieFileInfo { Id = 200, QualityCutoffNotMet = false }, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Above Cutoff", Status = "released", Monitored = true, HasFile = true, MovieFile = new MovieFileInfo { Id = 300, QualityCutoffNotMet = false }, Tags = [] }
            ]);

        _radarrClient
            .GetQualityProfilesAsync(radarrInstance)
            .Returns([new ArrQualityProfile { Id = 0, UpgradeAllowed = true }]);

        SearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1);
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — only movie 2 (below CF cutoff) should be searched; movie 3 (above cutoff) excluded
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.Id.ShouldBe(2);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_UseCutoffAndUseCustomFormatScore_OrLogic()
    {
        // Arrange — both toggles on: a movie qualifies if it fails EITHER filter
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = true,
            UseCustomFormatScore = true
        });

        // Movie 2: cutoff met, CF score below cutoff → qualifies via CF
        _fixture.EventsContext.CustomFormatScoreEntries.Add(new CustomFormatScoreEntry
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 2,
            ItemType = InstanceType.Radarr,
            CurrentScore = 10,
            CutoffScore = 50,
            Title = "CF Below"
        });
        // Movie 3: cutoff not met, CF score above cutoff → qualifies via cutoff
        _fixture.EventsContext.CustomFormatScoreEntries.Add(new CustomFormatScoreEntry
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 3,
            ItemType = InstanceType.Radarr,
            CurrentScore = 60,
            CutoffScore = 50,
            Title = "Cutoff Not Met"
        });
        // Movie 4: cutoff met, CF score above cutoff → excluded (both met)
        _fixture.EventsContext.CustomFormatScoreEntries.Add(new CustomFormatScoreEntry
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 4,
            ItemType = InstanceType.Radarr,
            CurrentScore = 60,
            CutoffScore = 50,
            Title = "Both Met"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 2, Title = "CF Below", Status = "released", Monitored = true, HasFile = true, MovieFile = new MovieFileInfo { Id = 200, QualityCutoffNotMet = false }, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Cutoff Not Met", Status = "released", Monitored = true, HasFile = true, MovieFile = new MovieFileInfo { Id = 300, QualityCutoffNotMet = true }, Tags = [] },
                new SearchableMovie { Id = 4, Title = "Both Met", Status = "released", Monitored = true, HasFile = true, MovieFile = new MovieFileInfo { Id = 400, QualityCutoffNotMet = false }, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 2, Title = "CF Below", Status = "released", Monitored = true, HasFile = true, MovieFile = new MovieFileInfo { Id = 200, QualityCutoffNotMet = false }, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Cutoff Not Met", Status = "released", Monitored = true, HasFile = true, MovieFile = new MovieFileInfo { Id = 300, QualityCutoffNotMet = true }, Tags = [] },
                new SearchableMovie { Id = 4, Title = "Both Met", Status = "released", Monitored = true, HasFile = true, MovieFile = new MovieFileInfo { Id = 400, QualityCutoffNotMet = false }, Tags = [] }
            ]);

        _radarrClient
            .GetQualityProfilesAsync(radarrInstance)
            .Returns([new ArrQualityProfile { Id = 0, UpgradeAllowed = true }]);

        List<SearchItem> capturedSearchItems = [];
        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItems.Add(ci.ArgAt<SearchItem>(1));
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act — run twice: selector picks one per run, second run picks the other from the remaining unsearched
        await sut.ExecuteAsync();
        await sut.ExecuteAsync();

        // Assert — both OR branches produced a search, and the excluded candidate was never selected
        capturedSearchItems.ShouldContain(item => item.Id == 2);
        capturedSearchItems.ShouldContain(item => item.Id == 3);
        capturedSearchItems.ShouldNotContain(item => item.Id == 4);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_UseCustomFormatScore_UpgradesDisabledProfile_ExcludesBelowCutoffMovie()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = false,
            UseCustomFormatScore = true
        });

        _fixture.EventsContext.CustomFormatScoreEntries.Add(new CustomFormatScoreEntry
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 2,
            ItemType = InstanceType.Radarr,
            CurrentScore = 10,
            CutoffScore = 50,
            Title = "Below Cutoff"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 2, Title = "Below Cutoff", Status = "released", Monitored = true, HasFile = true, QualityProfileId = 0, MovieFile = new MovieFileInfo { Id = 200, QualityCutoffNotMet = false }, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 2, Title = "Below Cutoff", Status = "released", Monitored = true, HasFile = true, QualityProfileId = 0, MovieFile = new MovieFileInfo { Id = 200, QualityCutoffNotMet = false }, Tags = [] }
            ]);

        _radarrClient
            .GetQualityProfilesAsync(radarrInstance)
            .Returns([new ArrQualityProfile { Id = 0, UpgradeAllowed = false }]);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_UseCustomFormatScore_UpgradesDisabledProfile_SearchesOnlyMissingMovie()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = false,
            UseCustomFormatScore = true
        });

        _fixture.EventsContext.CustomFormatScoreEntries.Add(new CustomFormatScoreEntry
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 2,
            ItemType = InstanceType.Radarr,
            CurrentScore = 10,
            CutoffScore = 50,
            Title = "Below Cutoff"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Missing Movie", Status = "released", Monitored = true, HasFile = false, QualityProfileId = 0, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Below Cutoff", Status = "released", Monitored = true, HasFile = true, QualityProfileId = 0, MovieFile = new MovieFileInfo { Id = 200, QualityCutoffNotMet = false }, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Missing Movie", Status = "released", Monitored = true, HasFile = false, QualityProfileId = 0, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Below Cutoff", Status = "released", Monitored = true, HasFile = true, QualityProfileId = 0, MovieFile = new MovieFileInfo { Id = 200, QualityCutoffNotMet = false }, Tags = [] }
            ]);

        _radarrClient
            .GetQualityProfilesAsync(radarrInstance)
            .Returns([new ArrQualityProfile { Id = 0, UpgradeAllowed = false }]);

        SearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1);
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.Id.ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_UseCutoffAndUseCustomFormatScore_UpgradesDisabledProfile_StillSearchesCutoffNotMet()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = true,
            UseCustomFormatScore = true
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 3, Title = "Cutoff Not Met", Status = "released", Monitored = true, HasFile = true, QualityProfileId = 0, MovieFile = new MovieFileInfo { Id = 300, QualityCutoffNotMet = true }, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 3, Title = "Cutoff Not Met", Status = "released", Monitored = true, HasFile = true, QualityProfileId = 0, MovieFile = new MovieFileInfo { Id = 300, QualityCutoffNotMet = true }, Tags = [] }
            ]);

        _radarrClient
            .GetQualityProfilesAsync(radarrInstance)
            .Returns([new ArrQualityProfile { Id = 0, UpgradeAllowed = false }]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        await _fixture.EventPublisher.Received(1)
            .PublishSearchTriggered(
                "Cutoff Not Met",
                SeekerSearchType.Proactive,
                SeekerSearchReason.QualityCutoffNotMet,
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                Arg.Any<SeekerContentKind?>());
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_UseCustomFormatScoreDisabled_DoesNotFetchQualityProfiles()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = false,
            UseCustomFormatScore = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Missing Movie", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Missing Movie", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        await _radarrClient.DidNotReceive()
            .GetQualityProfilesAsync(Arg.Any<ArrInstance>());
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_SearchReason_Missing()
    {
        // Arrange — missing movie should publish with SeekerSearchReason.Missing
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Missing Movie", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Missing Movie", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — event published with reason Missing
        await _fixture.EventPublisher.Received(1)
            .PublishSearchTriggered(
                "Missing Movie",
                SeekerSearchType.Proactive,
                SeekerSearchReason.Missing,
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                Arg.Any<SeekerContentKind?>());
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_ExcludesNonReleasedMovies()
    {
        // Arrange — only movies with status "released" should be candidates
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Announced Movie", Status = "announced", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 2, Title = "In Cinemas Movie", Status = "inCinemas", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Released Movie", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Announced Movie", Status = "announced", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 2, Title = "In Cinemas Movie", Status = "inCinemas", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Released Movie", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        SearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1);
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — only the released movie should be searched
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.Id.ShouldBe(3);
    }

    #endregion

    #region Sonarr Proactive Search Filters

    [Fact]
    public async Task ExecuteAsync_Sonarr_MissingOnly_ExcludesEpisodesWithFiles()
    {
        // Arrange — both toggles off: only episodes without files should be searched
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = false,
            UseCustomFormatScore = false,
            SonarrSearchMode = SonarrSearchMode.Season
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 8 } }
            ]));

        var pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 100, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — only season 1 (missing episode) should be searched, not season 2 (has file)
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.Id.ShouldBe(1); // Season 1
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_UseCutoff_ExcludesEpisodesMeetingCutoff()
    {
        // Arrange — UseCutoff enabled: episodes with cutoff met should be excluded
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = true,
            UseCustomFormatScore = false,
            SonarrSearchMode = SonarrSearchMode.Season
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 8 } }
            ]));

        var pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance, missingCandidates: [], cutoffUnmetCandidates:
        [
            // Season 1: has file, cutoff NOT met → should be searched
            new SearchableEpisode { Id = 100, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = true, EpisodeFileId = 500 }
            // Season 2's episode (cutoff MET) is not in the wanted list at all → excluded
        ]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — only season 1 (cutoff not met) should be searched
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.Id.ShouldBe(1); // Season 1
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_UseCustomFormatScore_ExcludesEpisodesAboveCutoff()
    {
        // Arrange — UseCustomFormatScore enabled: episodes with CF score at/above cutoff excluded
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = false,
            UseCustomFormatScore = true,
            SonarrSearchMode = SonarrSearchMode.Season
        });

        // CF score entries keyed by EpisodeId for Sonarr
        _fixture.EventsContext.CustomFormatScoreEntries.Add(new CustomFormatScoreEntry
        {
            ArrInstanceId = sonarrInstance.Id,
            ExternalItemId = 10, // SeriesId
            EpisodeId = 100,
            ItemType = InstanceType.Sonarr,
            SeasonNumber = 1,
            AirDateUtc = _fixture.TimeProvider.GetUtcNow().AddDays(-30),
            CurrentScore = 10,
            CutoffScore = 50,
            Title = "Below CF Cutoff"
        });
        _fixture.EventsContext.CustomFormatScoreEntries.Add(new CustomFormatScoreEntry
        {
            ArrInstanceId = sonarrInstance.Id,
            ExternalItemId = 10,
            EpisodeId = 101,
            ItemType = InstanceType.Sonarr,
            SeasonNumber = 2,
            AirDateUtc = _fixture.TimeProvider.GetUtcNow().AddDays(-30),
            CurrentScore = 60,
            CutoffScore = 50,
            Title = "Above CF Cutoff"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 10 } }
            ]));

        _sonarrClient
            .GetQualityProfilesAsync(sonarrInstance)
            .Returns([new ArrQualityProfile { Id = 0, UpgradeAllowed = true }]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — only season 1 (below CF cutoff) should be searched
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.Id.ShouldBe(1); // Season 1
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_UseCustomFormatScore_UpgradesDisabledProfile_ExcludesBelowCutoffEpisode()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = false,
            UseCustomFormatScore = true
        });

        _fixture.EventsContext.CustomFormatScoreEntries.Add(new CustomFormatScoreEntry
        {
            ArrInstanceId = sonarrInstance.Id,
            ExternalItemId = 10,
            EpisodeId = 100,
            ItemType = InstanceType.Sonarr,
            SeasonNumber = 1,
            AirDateUtc = _fixture.TimeProvider.GetUtcNow().AddDays(-30),
            CurrentScore = 10,
            CutoffScore = 50,
            Title = "Below CF Cutoff"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, QualityProfileId = 0, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 9 } }
            ]));

        _sonarrClient
            .GetQualityProfilesAsync(sonarrInstance)
            .Returns([new ArrQualityProfile { Id = 0, UpgradeAllowed = false }]);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: the CF candidate's profile has upgrades disabled, so nothing is searched
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_UseCustomFormatScoreDisabled_DoesNotFetchQualityProfiles()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = false,
            UseCustomFormatScore = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Fully Downloaded Series", Status = "continuing", Monitored = true, QualityProfileId = 1, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 10 } }
            ]));

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        await _sonarrClient.DidNotReceive()
            .GetQualityProfilesAsync(Arg.Any<ArrInstance>());
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_MonitoredOnlyTrue_ExcludesUnmonitoredSeries()
    {
        // Arrange: MonitoredOnly true: unmonitored series should be excluded
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = true
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Monitored Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 5 } },
                new SearchableSeries { Id = 20, Title = "Unmonitored Series", Status = "continuing", Monitored = false, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 5 } }
            ]));

        var pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 100, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false },
            new SearchableEpisode { Id = 200, SeriesId = 20, SeasonNumber = 1, EpisodeNumber = 1, Monitored = false, AirDateUtc = pastDate, HasFile = false }
        ]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: only the monitored series (10) was eligible, series 20 dropped out of the library at the streaming filter
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.SeriesId.ShouldBe(10);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_SkipTags_ExcludesTaggedSeries()
    {
        // Arrange: series with skip tag should be excluded
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            SkipTags = ["no-search"]
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Normal Series", Status = "continuing", Monitored = true, Tags = [1], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 5 } },
                new SearchableSeries { Id = 20, Title = "Skipped Series", Status = "continuing", Monitored = true, Tags = [2], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 5 } }
            ]));

        _sonarrClient
            .GetAllTagsAsync(sonarrInstance)
            .Returns(
            [
                new Tag { Id = 1, Label = "anime" },
                new Tag { Id = 2, Label = "no-search" }
            ]);

        var pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 100, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false },
            new SearchableEpisode { Id = 200, SeriesId = 20, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: the skip-tagged series dropped out of the library filter, so only series 10 was searched
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.SeriesId.ShouldBe(10);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_IncludeTags_ExcludesSeriesWithoutIncludedTag()
    {
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            IncludeTags = ["anime"]
        });
        await _fixture.DataContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Included Series", Status = "continuing", Monitored = true, Tags = [1], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 5 } },
                new SearchableSeries { Id = 20, Title = "Untagged Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 5 } }
            ]));

        _sonarrClient
            .GetAllTagsAsync(sonarrInstance)
            .Returns([new Tag { Id = 1, Label = "anime" }]);

        DateTime pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 100, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false },
            new SearchableEpisode { Id = 200, SeriesId = 20, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        await sut.ExecuteAsync();

        // Assert: the untagged series dropped out of the library filter, so only series 10 was searched
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.SeriesId.ShouldBe(10);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_FullyDownloadedSeries_ExcludedWhenMissingOnly()
    {
        // Arrange: series with all episodes downloaded should be excluded when no upgrade filters are on
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = false,
            UseCustomFormatScore = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableSeries>([
                // Fully downloaded: EpisodeFileCount == EpisodeCount
                new SearchableSeries { Id = 10, Title = "Complete Series", Status = "ended", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 10 } },
                // Has missing episodes
                new SearchableSeries { Id = 20, Title = "Incomplete Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 5 } }
            ]));

        var pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        // Series 10 has no missing episode (fully downloaded); only series 20 does
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 200, SeriesId = 20, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: the fully downloaded series has no missing episode, so only series 20 was searched
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.SeriesId.ShouldBe(20);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_NeverCallsPerSeriesEpisodeEndpoints()
    {
        // Arrange: proactive search reads the wanted/cutoff lists, never the per-series endpoints
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = true
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 5 } }
            ]));

        var pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
            missingCandidates: [new SearchableEpisode { Id = 100, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false }],
            cutoffUnmetCandidates: [new SearchableEpisode { Id = 101, SeriesId = 10, SeasonNumber = 2, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = true }]);

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: the old per-series endpoints are never used for proactive search
        await _sonarrClient.DidNotReceive()
            .GetEpisodesAsync(Arg.Any<ArrInstance>(), Arg.Any<long>(), Arg.Any<CancellationToken>());
        await _sonarrClient.DidNotReceive()
            .GetEpisodeFilesAsync(Arg.Any<ArrInstance>(), Arg.Any<long>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_MonitoredOnlyFalse_ReadsBothMonitoredAndUnmonitoredMissing()
    {
        // Arrange
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([]));

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: both monitored and unmonitored missing reads happen when MonitoredOnly is false
        await _sonarrClient.Received(1)
            .GetMissingEpisodesAsync(sonarrInstance, true, Arg.Any<CancellationToken>());
        await _sonarrClient.Received(1)
            .GetMissingEpisodesAsync(sonarrInstance, false, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_MonitoredOnlyTrue_OnlyReadsMonitoredMissing()
    {
        // Arrange
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = true
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([]));

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: only the monitored read happens when MonitoredOnly is true
        await _sonarrClient.Received(1)
            .GetMissingEpisodesAsync(sonarrInstance, true, Arg.Any<CancellationToken>());
        await _sonarrClient.DidNotReceive()
            .GetMissingEpisodesAsync(sonarrInstance, false, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_CustomFormatScoreEntryWithoutSeasonNumber_IsNotACandidate()
    {
        // Arrange: a CF score row synced before the season column existed carries no season
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = false,
            UseCustomFormatScore = true
        });

        _fixture.EventsContext.CustomFormatScoreEntries.Add(new CustomFormatScoreEntry
        {
            ArrInstanceId = sonarrInstance.Id,
            ExternalItemId = 10,
            EpisodeId = 100,
            ItemType = InstanceType.Sonarr,
            SeasonNumber = null,
            CurrentScore = 10,
            CutoffScore = 50,
            Title = "No Season Yet"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 10 } }
            ]));

        _sonarrClient
            .GetQualityProfilesAsync(sonarrInstance)
            .Returns([new ArrQualityProfile { Id = 0, UpgradeAllowed = true }]);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: no season to search, so nothing was searched
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_CustomFormatScoreEntryWithNullAirDate_IsNotACandidate()
    {
        // Arrange: a CF score row synced before the air date column existed carries no air date
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = false,
            UseCustomFormatScore = true
        });

        _fixture.EventsContext.CustomFormatScoreEntries.Add(new CustomFormatScoreEntry
        {
            ArrInstanceId = sonarrInstance.Id,
            ExternalItemId = 10,
            EpisodeId = 100,
            ItemType = InstanceType.Sonarr,
            SeasonNumber = 1,
            AirDateUtc = null,
            CurrentScore = 10,
            CutoffScore = 50,
            Title = "No Air Date Yet"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 10 } }
            ]));

        _sonarrClient
            .GetQualityProfilesAsync(sonarrInstance)
            .Returns([new ArrQualityProfile { Id = 0, UpgradeAllowed = true }]);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: no air date to check against the grace period, so nothing was searched
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_CustomFormatScoreEntryWithinGracePeriod_IsNotACandidate()
    {
        // Arrange: grace period of 24 hours, entry's episode aired 1 hour ago
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        config.PostReleaseGraceHours = 24;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = false,
            UseCustomFormatScore = true
        });

        _fixture.EventsContext.CustomFormatScoreEntries.Add(new CustomFormatScoreEntry
        {
            ArrInstanceId = sonarrInstance.Id,
            ExternalItemId = 10,
            EpisodeId = 100,
            ItemType = InstanceType.Sonarr,
            SeasonNumber = 1,
            AirDateUtc = _fixture.TimeProvider.GetUtcNow().AddHours(-1),
            CurrentScore = 10,
            CutoffScore = 50,
            Title = "Recently Aired"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 10 } }
            ]));

        _sonarrClient
            .GetQualityProfilesAsync(sonarrInstance)
            .Returns([new ArrQualityProfile { Id = 0, UpgradeAllowed = true }]);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: episode is within the grace period, so nothing was searched
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_CustomFormatScoreEntryWithSeasonNumber_SearchesThatSeasonWithCustomFormatReason()
    {
        // Arrange
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = false,
            UseCustomFormatScore = true,
            SonarrSearchMode = SonarrSearchMode.Season
        });

        _fixture.EventsContext.CustomFormatScoreEntries.Add(new CustomFormatScoreEntry
        {
            ArrInstanceId = sonarrInstance.Id,
            ExternalItemId = 10,
            EpisodeId = 100,
            ItemType = InstanceType.Sonarr,
            SeasonNumber = 3,
            AirDateUtc = _fixture.TimeProvider.GetUtcNow().AddDays(-30),
            CurrentScore = 10,
            CutoffScore = 50,
            Title = "Below CF Cutoff"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 10 } }
            ]));

        _sonarrClient
            .GetQualityProfilesAsync(sonarrInstance)
            .Returns([new ArrQualityProfile { Id = 0, UpgradeAllowed = true }]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: season 3 was searched for a custom-format score upgrade
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.Id.ShouldBe(3);
        capturedSearchItem.SeriesId.ShouldBe(10);

        await _fixture.EventPublisher.Received(1)
            .PublishSearchTriggered(
                Arg.Any<string>(),
                SeekerSearchType.Proactive,
                SeekerSearchReason.CustomFormatScoreBelowCutoff,
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                Arg.Any<SeekerContentKind?>());
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_CustomFormatScoreEntryWithoutEpisodeNumber_NameFallsBackToCachedTitle()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = false,
            UseCustomFormatScore = true
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        _fixture.EventsContext.CustomFormatScoreEntries.Add(new CustomFormatScoreEntry
        {
            ArrInstanceId = sonarrInstance.Id,
            ExternalItemId = 10,
            EpisodeId = 400,
            ItemType = InstanceType.Sonarr,
            SeasonNumber = 0,
            AirDateUtc = _fixture.TimeProvider.GetUtcNow().AddDays(-30),
            CurrentScore = 10,
            CutoffScore = 50,
            Title = "Cached Special Title"
        });
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 10 } }
            ]));

        _sonarrClient
            .GetQualityProfilesAsync(sonarrInstance)
            .Returns([new ArrQualityProfile { Id = 0, UpgradeAllowed = true }]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.SearchType.ShouldBe(SeriesSearchType.Episode);
        capturedSearchItem.Id.ShouldBe(400);

        SeekerHistory? history = await _fixture.EventsContext.SeekerHistory
            .FirstOrDefaultAsync(h => h.ArrInstanceId == sonarrInstance.Id);
        history.ShouldNotBeNull();
        history.ItemTitle.ShouldBe("Cached Special Title");
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_CustomFormatScoreEntry_UpgradesDisabledProfile_IsSkipped()
    {
        // Arrange: the series' quality profile has upgrades disabled, so the CF candidate is dropped
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = false,
            UseCustomFormatScore = true
        });

        _fixture.EventsContext.CustomFormatScoreEntries.Add(new CustomFormatScoreEntry
        {
            ArrInstanceId = sonarrInstance.Id,
            ExternalItemId = 10,
            EpisodeId = 100,
            ItemType = InstanceType.Sonarr,
            SeasonNumber = 1,
            AirDateUtc = _fixture.TimeProvider.GetUtcNow().AddDays(-30),
            CurrentScore = 10,
            CutoffScore = 50,
            Title = "Below CF Cutoff"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, QualityProfileId = 5, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 10 } }
            ]));

        _sonarrClient
            .GetQualityProfilesAsync(sonarrInstance)
            .Returns([new ArrQualityProfile { Id = 5, UpgradeAllowed = false }]);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: nothing was searched because the profile disallows upgrades
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_MissingEpisodeInsideGracePeriod_IsSkipped()
    {
        // Arrange: grace period of 24 hours, episode aired 1 hour ago
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        config.PostReleaseGraceHours = 24;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 9 } }
            ]));

        var now = _fixture.TimeProvider.GetUtcNow().UtcDateTime;
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 100, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = now.AddHours(-1), HasFile = false }
        ]);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: the episode is still within the grace period, so nothing was searched
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_EveryEligibleSeasonQueued_NoSearchAndCurrentCycleIdUnchanged()
    {
        // Arrange: the only eligible season is already in the download queue
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId,
            SonarrSearchMode = SonarrSearchMode.Season
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        QueueRecord[] queuedRecords =
        [
            new() { Id = 1, Title = "Series Episode", DownloadId = "hash1", Protocol = "torrent", SizeLeft = 1000, SeriesId = 10, SeasonNumber = 1, TrackedDownloadState = "downloading" }
        ];
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(queuedRecords.ToList());

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 9 } }
            ]));

        var pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 100, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: the only eligible season was queued, so no search and no new cycle
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());

        var instanceConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .FirstAsync(s => s.ArrInstanceId == sonarrInstance.Id);
        instanceConfig.CurrentCycleId.ShouldBe(currentCycleId);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_Cycle_EligibleNow_CountsEligibleSeasonsAcrossSeries()
    {
        // Arrange: series 10 has two eligible seasons, series 20 has one; the cycle counts seasons, not series
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Series Ten", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 20, EpisodeFileCount = 10 } },
                new SearchableSeries { Id = 20, Title = "Series Twenty", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 10, EpisodeFileCount = 5 } }
            ]));

        var pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 100, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false },
            new SearchableEpisode { Id = 101, SeriesId = 10, SeasonNumber = 2, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false },
            new SearchableEpisode { Id = 200, SeriesId = 20, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        var cycle = await _fixture.EventsContext.SeekerCycles
            .FirstAsync(c => c.ArrInstanceId == sonarrInstance.Id && !c.IsDryRun);
        cycle.EligibleNow.ShouldBe(3);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_Wanted404_SkipsSearchWithoutThrowing_StaleCleanupStillRuns()
    {
        // Arrange: Radarr older than v5.6 returns 404 for the wanted endpoints
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false
        });

        // Pre-existing history for a movie still present in the library
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 99,
            ItemType = InstanceType.Radarr,
            CycleId = Guid.NewGuid(),
            LastSearchedAt = _fixture.TimeProvider.GetUtcNow().AddDays(-1),
            ItemTitle = "Still In Library"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 99, Title = "Still In Library", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));

        _radarrClient
            .GetMissingMoviesAsync(radarrInstance, Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<List<SearchableMovie>>(
                new HttpRequestException("not found", null, System.Net.HttpStatusCode.NotFound)));

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act: must not throw
        await sut.ExecuteAsync();

        // Assert: no search triggered
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());

        // Assert: stale cleanup still ran, and the movie still in /movie keeps its history row
        var historyRows = await _fixture.EventsContext.SeekerHistory
            .Where(h => h.ArrInstanceId == radarrInstance.Id)
            .ToListAsync();
        historyRows.Count.ShouldBe(1);
        historyRows[0].ExternalItemId.ShouldBe(99L);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_CutoffUnmetMovie_SearchedOnlyWhenUseCutoffEnabled()
    {
        // Arrange: a movie with a file whose quality cutoff is not met
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            UseCutoff = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        SearchableMovie cutoffUnmetMovie = new()
        {
            Id = 1, Title = "Cutoff Not Met", Status = "released", Monitored = true, HasFile = true,
            MovieFile = new MovieFileInfo { Id = 500, QualityCutoffNotMet = true }, Tags = []
        };

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([cutoffUnmetMovie]));

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        // Act 1: UseCutoff off: the cutoff-unmet list is never read, movie is not searched
        StubRadarrWanted(radarrInstance, [cutoffUnmetMovie]);
        var sut1 = CreateSut();
        await sut1.ExecuteAsync();

        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
        await _radarrClient.DidNotReceive()
            .GetCutoffUnmetMoviesAsync(radarrInstance, Arg.Any<bool>(), Arg.Any<CancellationToken>());

        // Act 2: UseCutoff on: the movie is searched with reason QualityCutoffNotMet
        var instanceConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .FirstAsync(s => s.ArrInstanceId == radarrInstance.Id);
        instanceConfig.UseCutoff = true;
        await _fixture.DataContext.SaveChangesAsync();

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);

        var sut2 = CreateSut();
        await sut2.ExecuteAsync();

        await mockArrClient.Received(1)
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());

        await _fixture.EventPublisher.Received(1)
            .PublishSearchTriggered(
                "Cutoff Not Met",
                SeekerSearchType.Proactive,
                SeekerSearchReason.QualityCutoffNotMet,
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                Arg.Any<SeekerContentKind?>());
    }

    #endregion

    #region History and Side Effects

    [Fact]
    public async Task ExecuteAsync_Radarr_ProactiveSearch_SavesSearchHistory()
    {
        // Arrange
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var cycleId = Guid.NewGuid();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = cycleId
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — SeekerHistory entry created with correct data
        var history = await _fixture.EventsContext.SeekerHistory
            .FirstOrDefaultAsync(h => h.ArrInstanceId == radarrInstance.Id && h.ExternalItemId == 1);
        history.ShouldNotBeNull();
        history.ItemType.ShouldBe(InstanceType.Radarr);
        history.CycleId.ShouldBe(cycleId);
        history.ItemTitle.ShouldBe("Movie 1");
        history.SearchCount.ShouldBe(1);
        history.IsDryRun.ShouldBe(false);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_LiveRunAfterDryRun_CreatesSeparateHistoryRow()
    {
        // Arrange - a dry run searches the item first
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var cycleId = Guid.NewGuid();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = cycleId
        });
        await _fixture.DataContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        // Act - dry run writes a dry history row for the item
        _dryRunInterceptor.IsDryRunEnabled().Returns(true);
        await CreateSut().ExecuteAsync();

        // Act - a live run searches the same item
        _dryRunInterceptor.IsDryRunEnabled().Returns(false);
        await CreateSut().ExecuteAsync();

        // Assert - live run creates its own row, the dry row is untouched
        var history = await _fixture.EventsContext.SeekerHistory
            .FirstOrDefaultAsync(h => h.ArrInstanceId == radarrInstance.Id && h.ExternalItemId == 1 && !h.IsDryRun);
        history.ShouldNotBeNull();
        history.IsDryRun.ShouldBeFalse();
        history.SearchCount.ShouldBe(1);

        int dryRowCount = await _fixture.EventsContext.SeekerHistory
            .CountAsync(h => h.ArrInstanceId == radarrInstance.Id && h.ExternalItemId == 1 && h.IsDryRun);
        dryRowCount.ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_DryRunAfterLiveRun_DoesNotTouchLiveHistoryRow()
    {
        // Arrange - a live run searches the item first
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var cycleId = Guid.NewGuid();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = cycleId
        });
        await _fixture.DataContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        // Act - the live run writes a real history row
        _dryRunInterceptor.IsDryRunEnabled().Returns(false);
        await CreateSut().ExecuteAsync();

        // Act - advance past MinCycleTimeDays so the dry run re-selects the item
        // Dry run rolls its own cycle and leaves the live row alone
        _fixture.TimeProvider.Advance(TimeSpan.FromDays(8));
        _dryRunInterceptor.IsDryRunEnabled().Returns(true);
        await CreateSut().ExecuteAsync();

        // Assert - both runs search, the live row stays unchanged
        await mockArrClient.Received(2)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        var liveHistory = await _fixture.EventsContext.SeekerHistory
            .FirstOrDefaultAsync(h => h.ArrInstanceId == radarrInstance.Id && h.ExternalItemId == 1 && !h.IsDryRun);
        liveHistory.ShouldNotBeNull();
        liveHistory.CycleId.ShouldBe(cycleId);
        liveHistory.SearchCount.ShouldBe(1);

        // Assert - the dry cycle recorded the second search
        var dryHistory = await _fixture.EventsContext.SeekerHistory
            .FirstOrDefaultAsync(h => h.ArrInstanceId == radarrInstance.Id && h.ExternalItemId == 1 && h.IsDryRun);
        dryHistory.ShouldNotBeNull();
        dryHistory.CycleId.ShouldNotBe(cycleId);
        dryHistory.SearchCount.ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_ProactiveSearch_SavesCommandTracker()
    {
        // Arrange
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(42L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — SeekerCommandTracker entry created
        var tracker = await _fixture.EventsContext.SeekerCommandTrackers
            .FirstOrDefaultAsync(t => t.ArrInstanceId == radarrInstance.Id);
        tracker.ShouldNotBeNull();
        tracker.CommandId.ShouldBe(42L);
        tracker.ExternalItemId.ShouldBe(1);
        tracker.ItemTitle.ShouldBe("Movie 1");
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_CleansUpStaleHistory()
    {
        // Arrange — history for a movie that no longer exists in the library
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var cycleId = Guid.NewGuid();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = cycleId
        });

        // Stale history for movie 99 (no longer in library)
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 99,
            ItemType = InstanceType.Radarr,
            CycleId = cycleId,
            LastSearchedAt = DateTime.UtcNow.AddDays(-5),
            ItemTitle = "Deleted Movie"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        // Library only has movie 1, not movie 99
        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — stale history for movie 99 should be cleaned up
        var staleHistory = await _fixture.EventsContext.SeekerHistory
            .FirstOrDefaultAsync(h => h.ExternalItemId == 99);
        staleHistory.ShouldBeNull();
    }

    [Fact]
    public async Task CleanupStaleHistoryAsync_DeletesMoreIdsThanSqliteParameterLimit()
    {
        const long keptLibraryId = 1;
        const int staleCount = 33_000;

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        DateTimeOffset now = _fixture.TimeProvider.GetUtcNow();
        List<SeekerHistory> history = new(staleCount + 1)
        {
            new()
            {
                ArrInstanceId = radarrInstance.Id,
                ExternalItemId = keptLibraryId,
                ItemType = InstanceType.Radarr,
                CycleId = Guid.NewGuid(),
                LastSearchedAt = now,
                ItemTitle = "Kept Movie",
            },
        };

        for (long id = keptLibraryId + 1; id <= keptLibraryId + staleCount; id++)
        {
            history.Add(new SeekerHistory
            {
                ArrInstanceId = radarrInstance.Id,
                ExternalItemId = id,
                ItemType = InstanceType.Radarr,
                CycleId = Guid.NewGuid(),
                LastSearchedAt = now,
                ItemTitle = $"Stale Movie {id}",
            });
        }

        _fixture.EventsContext.SeekerHistory.AddRange(history);
        await _fixture.EventsContext.SaveChangesAsync();

        SeekerJob sut = CreateSut();
        List<long> historyIds = history.Select(h => h.ExternalItemId).ToList();

        await sut.CleanupStaleHistoryAsync(radarrInstance.Id, InstanceType.Radarr, [keptLibraryId], historyIds);

        List<long> remainingIds = await _fixture.EventsContext.SeekerHistory
            .Where(h => h.ArrInstanceId == radarrInstance.Id)
            .Select(h => h.ExternalItemId)
            .ToListAsync();
        remainingIds.ShouldBe([keptLibraryId]);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_Cycle_EligibleNow_UpdatesToMatchEligibleMovies()
    {
        // Arrange
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Movie 3", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Movie 3", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        var cycle = await _fixture.EventsContext.SeekerCycles
            .FirstAsync(c => c.ArrInstanceId == radarrInstance.Id && !c.IsDryRun);
        cycle.EligibleNow.ShouldBe(3);
    }

    #endregion

    #region Dry Run and Config Edge Cases

    [Fact]
    public async Task ExecuteAsync_DryRun_ProactiveSearch_DoesNotSaveCommandTracker()
    {
        // Arrange — dry run proactive: search triggered, history saved with IsDryRun, no command tracker
        _dryRunInterceptor.IsDryRunEnabled().Returns(true);

        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — search was triggered
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        // History saved with IsDryRun = true
        var history = await _fixture.EventsContext.SeekerHistory
            .FirstOrDefaultAsync(h => h.ArrInstanceId == radarrInstance.Id);
        history.ShouldNotBeNull();
        history.IsDryRun.ShouldBe(true);

        // No command tracker saved
        var trackers = await _fixture.EventsContext.SeekerCommandTrackers.CountAsync();
        trackers.ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_DisabledSeekerInstance_Skipped()
    {
        // Arrange — SeekerInstanceConfig.Enabled = false should skip the instance entirely
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — no library fetched, no search triggered
        _radarrClient.DidNotReceive()
            .StreamAllMoviesAsync(Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>());
        _fixture.ArrClientFactory.DidNotReceive()
            .GetClient(Arg.Any<InstanceType>(), Arg.Any<float>());
    }

    [Fact]
    public async Task ExecuteAsync_ActiveDownloadLimitZero_DoesNotSkip()
    {
        // Arrange — ActiveDownloadLimit = 0 (disabled) should not skip even with many active downloads
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            ActiveDownloadLimit = 0
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        // Many active downloads — but limit is disabled
        QueueRecord[] activeDownloads =
        [
            new() { Id = 1, Title = "DL 1", DownloadId = "h1", Protocol = "torrent", SizeLeft = 1000, MovieId = 10, TrackedDownloadState = "downloading" },
            new() { Id = 2, Title = "DL 2", DownloadId = "h2", Protocol = "torrent", SizeLeft = 2000, MovieId = 20, TrackedDownloadState = "downloading" },
            new() { Id = 3, Title = "DL 3", DownloadId = "h3", Protocol = "torrent", SizeLeft = 3000, MovieId = 30, TrackedDownloadState = "downloading" }
        ];
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(activeDownloads.ToList());

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — search proceeded despite many active downloads
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_IgnoreStruckDownloads_ExcludesStruckDownloadFromLimit()
    {
        // Arrange: two queued downloads, a limit of two, one struck by the queue cleaner
        (ArrInstance radarrInstance, IArrClient mockArrClient) =
            await ArrangeActiveDownloadLimitScenarioAsync(true, "hash1", "hash2");
        await AddStrikeAsync("hash1", StrikeType.Stalled);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: the struck download frees a slot, so the search runs
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_IgnoreStruckDownloadsDisabled_CountsStruckDownload()
    {
        // Arrange: the same data with the toggle off, which is the default
        (ArrInstance radarrInstance, IArrClient mockArrClient) =
            await ArrangeActiveDownloadLimitScenarioAsync(false, "hash1", "hash2");
        await AddStrikeAsync("hash1", StrikeType.Stalled);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: Seeker counts the struck download, so the limit blocks the search
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_IgnoreStruckDownloads_CountsNonQueueCleanerStrike()
    {
        // Arrange: a dead torrent strike, which the download cleaner records
        (ArrInstance radarrInstance, IArrClient mockArrClient) =
            await ArrangeActiveDownloadLimitScenarioAsync(true, "hash1", "hash2");
        await AddStrikeAsync("hash1", StrikeType.DeadTorrent);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: the download still counts, so the limit blocks the search
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_IgnoreStruckDownloads_MatchesTheHashRegardlessOfCasing()
    {
        // Arrange: the arr sends an uppercase hash, the download client stored it lowercase
        (ArrInstance radarrInstance, IArrClient mockArrClient) =
            await ArrangeActiveDownloadLimitScenarioAsync(true, "ABC123", "DEF456");
        await AddStrikeAsync("abc123", StrikeType.SlowSpeed);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: Seeker discounts the download whatever the casing
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_IgnoreStruckDownloads_CountsACasingDuplicateOnce()
    {
        // Arrange: three queued downloads, a limit of two, one struck through both casings
        (ArrInstance radarrInstance, IArrClient mockArrClient) =
            await ArrangeActiveDownloadLimitScenarioAsync(true, "abc123", "def456", "ghi789");
        JobRun run = await AddQueueCleanerRunAsync(JobRunStatus.Completed);
        await AddStrikeAsync("abc123", StrikeType.Stalled, run);
        await AddStrikeAsync("ABC123", StrikeType.Stalled, run);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: both casings converged on one lowercase row carrying both strikes
        List<DownloadItem> storedItems = await _fixture.EventsContext.DownloadItems
            .AsNoTracking()
            .Include(d => d.Strikes)
            .ToListAsync();
        storedItems.Count.ShouldBe(1);
        storedItems[0].DownloadId.ShouldBe("abc123");
        storedItems[0].Strikes.Count.ShouldBe(2);

        // The struck download frees one slot, not two, so two downloads still hold the limit
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_IgnoreStruckDownloads_CountsStrikeFromAnEarlierRun()
    {
        // Arrange: struck two runs ago, then left alone by the newest run
        (ArrInstance radarrInstance, IArrClient mockArrClient) =
            await ArrangeActiveDownloadLimitScenarioAsync(true, "hash1", "hash2");
        JobRun previousRun = await AddQueueCleanerRunAsync(JobRunStatus.Completed, minutesAgo: 30);
        await AddStrikeAsync("hash1", StrikeType.Stalled, previousRun);
        await AddQueueCleanerRunAsync(JobRunStatus.Completed);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: the download recovered, so it holds its slot and the limit blocks the search
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(JobRunStatus.Failed)]
    public async Task ExecuteAsync_IgnoreStruckDownloads_IgnoresRunsThatDidNotComplete(JobRunStatus? status)
    {
        // Arrange: the newest run is still in flight or failed, so it only struck part of the queue
        (ArrInstance radarrInstance, IArrClient mockArrClient) =
            await ArrangeActiveDownloadLimitScenarioAsync(true, "hash1", "hash2");
        JobRun completedRun = await AddQueueCleanerRunAsync(JobRunStatus.Completed, minutesAgo: 30);
        await AddStrikeAsync("hash1", StrikeType.Stalled, completedRun);
        await AddQueueCleanerRunAsync(status);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: Seeker falls back to the last completed run, which struck the download
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_IgnoreStruckDownloads_IgnoresNewerCompletedRunFromAnotherJob()
    {
        // Arrange: another job completed after the Queue Cleaner run that recorded the strike
        (ArrInstance radarrInstance, IArrClient mockArrClient) =
            await ArrangeActiveDownloadLimitScenarioAsync(true, "hash1", "hash2");
        JobRun queueCleanerRun = await AddQueueCleanerRunAsync(JobRunStatus.Completed, minutesAgo: 30);
        await AddStrikeAsync("hash1", StrikeType.Stalled, queueCleanerRun);

        _fixture.EventsContext.JobRuns.Add(new JobRun
        {
            Type = JobType.DownloadCleaner,
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            Status = JobRunStatus.Completed
        });
        await _fixture.EventsContext.SaveChangesAsync();

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: only Queue Cleaner runs define which queue strikes are current
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_IgnoreStruckDownloads_CountsEverythingWithoutACompletedRun()
    {
        // Arrange: a strike recorded against a run that never completed
        (ArrInstance radarrInstance, IArrClient mockArrClient) =
            await ArrangeActiveDownloadLimitScenarioAsync(true, "hash1", "hash2");
        JobRun runningRun = await AddQueueCleanerRunAsync(null);
        await AddStrikeAsync("hash1", StrikeType.Stalled, runningRun);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: with nothing to read strikes from, every download counts
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_IgnoreStruckDownloads_ExcludesDownloadMarkedForRemoval()
    {
        // Arrange: the queue cleaner stops striking a download once it decides to remove it
        (ArrInstance radarrInstance, IArrClient mockArrClient) =
            await ArrangeActiveDownloadLimitScenarioAsync(true, "hash1", "hash2");
        JobRun previousRun = await AddQueueCleanerRunAsync(JobRunStatus.Completed, minutesAgo: 30);
        await AddStrikeAsync("hash1", StrikeType.Stalled, previousRun, isMarkedForRemoval: true);
        await AddQueueCleanerRunAsync(JobRunStatus.Completed);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: the condemned download frees a slot, so the search runs
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());
    }

    /// <summary>
    /// Arranges a proactive search whose only blocker is the active download limit of 2.
    /// </summary>
    private async Task<(ArrInstance Instance, IArrClient Client)> ArrangeActiveDownloadLimitScenarioAsync(
        bool ignoreStruckDownloads,
        params string[] queuedDownloadIds)
    {
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            ActiveDownloadLimit = 2,
            IgnoreStruckDownloads = ignoreStruckDownloads
        });
        await _fixture.DataContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        QueueRecord[] queueRecords = queuedDownloadIds
            .Select((downloadId, index) => new QueueRecord
            {
                Id = index + 1,
                Title = $"DL {index + 1}",
                DownloadId = downloadId,
                Protocol = "torrent",
                SizeLeft = 1000,
                MovieId = 10 + index,
                TrackedDownloadState = "downloading"
            })
            .ToArray();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(queueRecords.ToList());

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        return (radarrInstance, mockArrClient);
    }

    /// <summary>
    /// Records one strike against a download, the way the queue cleaner would.
    /// </summary>
    private async Task AddStrikeAsync(
        string storedDownloadId,
        StrikeType strikeType,
        JobRun? jobRun = null,
        bool isMarkedForRemoval = false)
    {
        jobRun ??= await AddQueueCleanerRunAsync(JobRunStatus.Completed);

        // The stored id is normalised, so another casing strikes the existing row.
        DownloadItem? downloadItem = await _fixture.EventsContext.DownloadItems
            .FirstOrDefaultAsync(d => d.DownloadId == storedDownloadId);

        if (downloadItem is null)
        {
            downloadItem = new DownloadItem
            {
                DownloadId = storedDownloadId,
                Title = storedDownloadId,
                IsMarkedForRemoval = isMarkedForRemoval
            };
            _fixture.EventsContext.DownloadItems.Add(downloadItem);
            await _fixture.EventsContext.SaveChangesAsync();
        }

        _fixture.EventsContext.Strikes.Add(new Strike
        {
            DownloadItemId = downloadItem.Id,
            JobRunId = jobRun.Id,
            Type = strikeType
        });
        await _fixture.EventsContext.SaveChangesAsync();
    }

    /// <summary>
    /// Records a queue cleaner job run, the newest one taking the latest start time.
    /// </summary>
    private async Task<JobRun> AddQueueCleanerRunAsync(JobRunStatus? status, int minutesAgo = 0)
    {
        JobRun jobRun = new()
        {
            Type = JobType.QueueCleaner,
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo),
            CompletedAt = status is null ? null : DateTimeOffset.UtcNow.AddMinutes(-minutesAgo),
            Status = status
        };
        _fixture.EventsContext.JobRuns.Add(jobRun);
        await _fixture.EventsContext.SaveChangesAsync();

        return jobRun;
    }

    #endregion

    #region Round-Robin — Additional

    [Fact]
    public async Task ExecuteAsync_RoundRobinDisabled_ProcessesAllInstances()
    {
        // Arrange — UseRoundRobin = false: all instances should be processed, not just one
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        config.UseRoundRobin = false;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance1 = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext, "http://radarr1:7878");
        var radarrInstance2 = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext, "http://radarr2:7878");

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance1.Id,
            ArrInstance = radarrInstance1,
            Enabled = true,
            MonitoredOnly = false
        });
        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance2.Id,
            ArrInstance = radarrInstance2,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance1, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance1, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);
        _radarrClient
            .StreamAllMoviesAsync(radarrInstance2, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance2, [
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — both instances had their libraries fetched
        _radarrClient.Received(1)
            .StreamAllMoviesAsync(radarrInstance1, Arg.Any<CancellationToken>());
        _radarrClient.Received(1)
            .StreamAllMoviesAsync(radarrInstance2, Arg.Any<CancellationToken>());
    }

    #endregion

    #region Replacement Edge Cases — Additional

    [Fact]
    public async Task ExecuteAsync_SonarrReplacement_WithSeriesId_BuildsSeriesSearchItem()
    {
        // Arrange — replacement queue item with SeriesId and SearchType should create a SeriesSearchItem
        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = sonarrInstance.Id,
            ItemId = 5,
            SeriesId = 42,
            SearchType = "Season",
            Title = "Test Series S02",
            CreatedAt = DateTime.UtcNow
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();
        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — a SeriesSearchItem was created with correct properties
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.Id.ShouldBe(5);
        capturedSearchItem.SeriesId.ShouldBe(42);
        capturedSearchItem.SearchType.ShouldBe(SeriesSearchType.Season);
    }

    [Fact]
    public async Task ExecuteAsync_SonarrEpisodeReplacement_TracksSeriesAndEpisode()
    {
        // Arrange — an episode replacement carries the episode id in ItemId
        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = sonarrInstance.Id,
            ItemId = 9001,
            SeriesId = 42,
            SearchType = "Episode",
            Title = "Example Show - S03E04",
            CreatedAt = DateTime.UtcNow
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — the tracker holds the series for the queue lookup and the episode for the match
        SeekerCommandTracker? tracker = await _fixture.EventsContext.SeekerCommandTrackers
            .FirstOrDefaultAsync(t => t.ArrInstanceId == sonarrInstance.Id);
        tracker.ShouldNotBeNull();
        tracker.ExternalItemId.ShouldBe(42);
        tracker.EpisodeId.ShouldBe(9001);
        tracker.SeasonNumber.ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_SonarrSeasonReplacement_TracksSeriesAndSeason()
    {
        // Arrange — a season replacement carries the season number in ItemId
        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = sonarrInstance.Id,
            ItemId = 3,
            SeriesId = 42,
            SearchType = "Season",
            Title = "Example Show S03",
            CreatedAt = DateTime.UtcNow
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        SeekerCommandTracker? tracker = await _fixture.EventsContext.SeekerCommandTrackers
            .FirstOrDefaultAsync(t => t.ArrInstanceId == sonarrInstance.Id);
        tracker.ShouldNotBeNull();
        tracker.ExternalItemId.ShouldBe(42);
        tracker.EpisodeId.ShouldBe(0);
        tracker.SeasonNumber.ShouldBe(3);
    }

    [Fact]
    public async Task ExecuteAsync_SonarrSeasonReplacement_DequeuesDuplicatesWithOneSearch()
    {
        // Arrange
        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);
        DateTime createdAt = DateTime.UtcNow.AddMinutes(-10);

        for (int copy = 0; copy < 3; copy++)
        {
            _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
            {
                ArrInstanceId = sonarrInstance.Id,
                ItemId = 3,
                SeriesId = 42,
                SearchType = "Season",
                Title = "Example Show S03",
                CreatedAt = createdAt.AddMinutes(copy)
            });
        }

        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = sonarrInstance.Id,
            ItemId = 4,
            SeriesId = 42,
            SearchType = "Season",
            Title = "Example Show S04",
            CreatedAt = createdAt.AddMinutes(1)
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        await mockArrClient.Received(1)
            .SearchItemAsync(sonarrInstance, Arg.Any<SearchItem>());

        List<SearchQueueItem> remaining = await _fixture.EventsContext.SearchQueue.AsNoTracking().ToListAsync();
        remaining.Count.ShouldBe(1);
        remaining[0].ItemId.ShouldBe(4);
    }

    [Fact]
    public async Task ExecuteAsync_RadarrReplacement_DequeuesDuplicatesWithOneSearch()
    {
        // Arrange
        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        DateTime createdAt = DateTime.UtcNow.AddMinutes(-10);

        for (int copy = 0; copy < 3; copy++)
        {
            _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
            {
                ArrInstanceId = radarrInstance.Id,
                ItemId = 42,
                Title = "Test Movie",
                CreatedAt = createdAt.AddMinutes(copy)
            });
        }

        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = radarrInstance.Id,
            ItemId = 43,
            Title = "Other Movie",
            CreatedAt = createdAt.AddMinutes(1)
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        List<SearchQueueItem> remaining = await _fixture.EventsContext.SearchQueue.AsNoTracking().ToListAsync();
        remaining.Count.ShouldBe(1);
        remaining[0].ItemId.ShouldBe(43);
    }

    [Fact]
    public async Task ExecuteAsync_RadarrReplacement_TracksTheMovie()
    {
        // Arrange
        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = radarrInstance.Id,
            ItemId = 55,
            Title = "Example Movie",
            CreatedAt = DateTime.UtcNow
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        SeekerCommandTracker? tracker = await _fixture.EventsContext.SeekerCommandTrackers
            .FirstOrDefaultAsync(t => t.ArrInstanceId == radarrInstance.Id);
        tracker.ShouldNotBeNull();
        tracker.ExternalItemId.ShouldBe(55);
        tracker.EpisodeId.ShouldBe(0);
        tracker.SeasonNumber.ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_ReplacementSearchFails_StillDequesItem()
    {
        // Arrange — SearchItemAsync throws, but the item should still be removed from the queue
        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = radarrInstance.Id,
            ItemId = 42,
            Title = "Failing Movie",
            CreatedAt = DateTime.UtcNow
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .ThrowsAsync(new HttpRequestException("Not found", null, HttpStatusCode.NotFound));

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert — item was still dequeued (finally block)
        var remaining = await _fixture.EventsContext.SearchQueue.CountAsync();
        remaining.ShouldBe(0);
    }

    #endregion

    #region Realtime Notifications

    [Fact]
    public async Task ExecuteAsync_ProactiveSearch_SendsSearchStatsUpdated()
    {
        // Arrange
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        await _statusNotifier.Received(1).NotifySearchStatsUpdatedAsync(Arg.Any<CancellationToken>());
    }

    #endregion

    #region Dry Run Cycle Simulation

    [Fact]
    public async Task ExecuteAsync_Radarr_DryRun_CycleComplete_ProgressesAcrossRuns()
    {
        // Arrange - both movies searched live, min cycle time elapsed
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();
        var now = _fixture.TimeProvider.GetUtcNow().UtcDateTime;

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId
        });

        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 1,
            ItemType = InstanceType.Radarr,
            CycleId = currentCycleId,
            LastSearchedAt = now.AddDays(-10),
            ItemTitle = "Movie 1"
        });
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 2,
            ItemType = InstanceType.Radarr,
            CycleId = currentCycleId,
            LastSearchedAt = now.AddDays(-10),
            ItemTitle = "Movie 2"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        List<long> searchedMovieIds = [];
        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                searchedMovieIds.Add(ci.ArgAt<SearchItem>(1).Id);
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        _dryRunInterceptor.IsDryRunEnabled().Returns(true);

        // Act - two dry runs
        await CreateSut().ExecuteAsync();
        await CreateSut().ExecuteAsync();

        // Assert - each run picked a different movie
        searchedMovieIds.Count.ShouldBe(2);
        searchedMovieIds[0].ShouldNotBe(searchedMovieIds[1]);
        searchedMovieIds.OrderBy(id => id).ShouldBe(new List<long> { 1, 2 });

        // Assert - dry rows share one new cycle
        List<SeekerHistory> dryRows = await _fixture.EventsContext.SeekerHistory
            .AsNoTracking()
            .Where(h => h.ArrInstanceId == radarrInstance.Id && h.IsDryRun)
            .ToListAsync();
        dryRows.Count.ShouldBe(2);
        dryRows.Select(h => h.CycleId).Distinct().Count().ShouldBe(1);
        dryRows[0].CycleId.ShouldNotBe(currentCycleId);

        // Assert - live rows untouched
        List<SeekerHistory> liveRows = await _fixture.EventsContext.SeekerHistory
            .AsNoTracking()
            .Where(h => h.ArrInstanceId == radarrInstance.Id && !h.IsDryRun)
            .ToListAsync();
        liveRows.Count.ShouldBe(2);
        liveRows.ShouldAllBe(h => h.CycleId == currentCycleId && h.SearchCount == 1);

        // Assert - live cycle id unchanged
        _fixture.DataContext.ChangeTracker.Clear();
        var reloadedConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .FirstAsync(s => s.ArrInstanceId == radarrInstance.Id);
        reloadedConfig.CurrentCycleId.ShouldBe(currentCycleId);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_DryRun_CompletedSimulatedCycle_RollsToAnotherNewCycle()
    {
        // Arrange - one movie searched live, min cycle time elapsed
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();
        var now = _fixture.TimeProvider.GetUtcNow().UtcDateTime;

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId
        });

        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 1,
            ItemType = InstanceType.Radarr,
            CycleId = currentCycleId,
            LastSearchedAt = now.AddDays(-10),
            ItemTitle = "Movie 1"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        _dryRunInterceptor.IsDryRunEnabled().Returns(true);

        // Act - first dry run rolls a dry cycle
        await CreateSut().ExecuteAsync();

        SeekerHistory firstDryRow = await _fixture.EventsContext.SeekerHistory
            .AsNoTracking()
            .FirstAsync(h => h.ArrInstanceId == radarrInstance.Id && h.IsDryRun);
        Guid firstDryCycleId = firstDryRow.CycleId;

        // Act - min cycle time passes, second dry run
        _fixture.TimeProvider.Advance(TimeSpan.FromDays(8));
        await CreateSut().ExecuteAsync();

        // Assert - second dry cycle, live cycle id unchanged
        SeekerHistory latestDryRow = await _fixture.EventsContext.SeekerHistory
            .AsNoTracking()
            .Where(h => h.ArrInstanceId == radarrInstance.Id && h.IsDryRun)
            .OrderByDescending(h => h.LastSearchedAt)
            .FirstAsync();
        latestDryRow.CycleId.ShouldNotBe(firstDryCycleId);
        latestDryRow.CycleId.ShouldNotBe(currentCycleId);

        _fixture.DataContext.ChangeTracker.Clear();
        var reloadedConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .FirstAsync(s => s.ArrInstanceId == radarrInstance.Id);
        reloadedConfig.CurrentCycleId.ShouldBe(currentCycleId);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_LiveRun_IgnoresSimulatedDryCycle()
    {
        // Arrange - a dry cycle left by an earlier dry run
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();
        var dryCycleId = Guid.NewGuid();
        var now = _fixture.TimeProvider.GetUtcNow().UtcDateTime;

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId
        });

        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 1,
            ItemType = InstanceType.Radarr,
            CycleId = dryCycleId,
            LastSearchedAt = now,
            ItemTitle = "Movie 1",
            IsDryRun = true
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        // Live run
        _dryRunInterceptor.IsDryRunEnabled().Returns(false);

        // Act
        await CreateSut().ExecuteAsync();

        // Assert - live run searches under the live cycle
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        SeekerHistory? liveRow = await _fixture.EventsContext.SeekerHistory
            .AsNoTracking()
            .FirstOrDefaultAsync(h => h.ArrInstanceId == radarrInstance.Id && !h.IsDryRun);
        liveRow.ShouldNotBeNull();
        liveRow.CycleId.ShouldBe(currentCycleId);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_DryRun_CycleComplete_ProgressesAcrossRuns()
    {
        // Arrange - both seasons searched live, min cycle time elapsed
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);
        Guid currentCycleId = Guid.NewGuid();
        DateTime now = _fixture.TimeProvider.GetUtcNow().UtcDateTime;

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId,
            SonarrSearchMode = SonarrSearchMode.Season
        });

        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = sonarrInstance.Id,
            ExternalItemId = 10,
            ItemType = InstanceType.Sonarr,
            SeasonNumber = 1,
            CycleId = currentCycleId,
            LastSearchedAt = now.AddDays(-10),
            ItemTitle = "Test Series"
        });
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = sonarrInstance.Id,
            ExternalItemId = 10,
            ItemType = InstanceType.Sonarr,
            SeasonNumber = 2,
            CycleId = currentCycleId,
            LastSearchedAt = now.AddDays(-10),
            ItemTitle = "Test Series"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 20, EpisodeFileCount = 10 } }
            ]));

        DateTime pastDate = now.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 100, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, HasFile = false, AirDateUtc = pastDate },
            new SearchableEpisode { Id = 101, SeriesId = 10, SeasonNumber = 2, EpisodeNumber = 1, Monitored = true, HasFile = false, AirDateUtc = pastDate }
        ]);

        List<long> searchedSeasons = [];
        mockArrClient
            .SearchItemAsync(sonarrInstance, Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                SeriesSearchItem searchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                searchedSeasons.Add(searchItem.Id);
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        _dryRunInterceptor.IsDryRunEnabled().Returns(true);

        // Act - two dry runs
        await CreateSut().ExecuteAsync();
        await CreateSut().ExecuteAsync();

        // Assert - each run picked a different season
        searchedSeasons.Count.ShouldBe(2);
        searchedSeasons[0].ShouldNotBe(searchedSeasons[1]);
        searchedSeasons.OrderBy(id => id).ShouldBe(new List<long> { 1L, 2L });

        // Assert - dry rows share one new cycle
        List<SeekerHistory> dryRows = await _fixture.EventsContext.SeekerHistory
            .AsNoTracking()
            .Where(h => h.ArrInstanceId == sonarrInstance.Id && h.IsDryRun)
            .ToListAsync();
        dryRows.Count.ShouldBe(2);
        dryRows.Select(h => h.CycleId).Distinct().Count().ShouldBe(1);
        dryRows[0].CycleId.ShouldNotBe(currentCycleId);

        // Assert - live rows untouched
        List<SeekerHistory> liveRows = await _fixture.EventsContext.SeekerHistory
            .AsNoTracking()
            .Where(h => h.ArrInstanceId == sonarrInstance.Id && !h.IsDryRun)
            .ToListAsync();
        liveRows.Count.ShouldBe(2);
        liveRows.ShouldAllBe(h => h.CycleId == currentCycleId && h.SearchCount == 1);

        // Assert - live cycle id unchanged
        _fixture.DataContext.ChangeTracker.Clear();
        SeekerInstanceConfig reloadedConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .FirstAsync(s => s.ArrInstanceId == sonarrInstance.Id);
        reloadedConfig.CurrentCycleId.ShouldBe(currentCycleId);
    }

    #endregion

    #region Recent Grab Window

    [Fact]
    public async Task ExecuteAsync_Radarr_ExcludesRecentlyGrabbedMovie()
    {
        // Arrange: movie 2 was grabbed recently, movie 1 is still eligible
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            RecentGrabWindowHours = 24
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .GetRecentlyGrabbedMovieIdsAsync(radarrInstance, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns([2L]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, Tags = [] }
            ]);

        HashSet<SearchItem>? capturedSearchItems = null;
        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItems = [ci.ArgAt<SearchItem>(1)];
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: only movie 1 was searched
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        capturedSearchItems.ShouldNotBeNull();
        capturedSearchItems.ShouldNotContain(item => item.Id == 2);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_ExcludesSeasonWithRecentlyGrabbedEpisode()
    {
        // Arrange: season 1 of series 10 had an episode grabbed recently, season 2 stays eligible
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            RecentGrabWindowHours = 24,
            SonarrSearchMode = SonarrSearchMode.Season
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .GetRecentlyGrabbedEpisodesAsync(sonarrInstance, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns([(10L, 1L, 100L)]);

        _sonarrClient
            .StreamAllSeriesAsync(Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(
            ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 20, EpisodeFileCount = 10 } }
            ]));

        DateTime pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 100, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false },
            new SearchableEpisode { Id = 101, SeriesId = 10, SeasonNumber = 2, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = (SeriesSearchItem)ci.ArgAt<SearchItem>(1);
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: only season 2 was searched
        await mockArrClient.Received(1)
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());

        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem!.Id.ShouldBe(2L);
    }

    [Fact]
    public async Task ExecuteAsync_RecentGrabWindowZero_DoesNotReadGrabHistory()
    {
        // Arrange: window disabled, history read should be skipped entirely
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            RecentGrabWindowHours = 0
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([]));
        StubRadarrWanted(radarrInstance, []);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: history endpoint was never queried
        await _radarrClient.DidNotReceive()
            .GetRecentlyGrabbedMovieIdsAsync(Arg.Any<ArrInstance>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_GrabHistoryReadThrows_SkipsInstanceWithoutSearching()
    {
        // Arrange: the history read fails, so the instance must be skipped entirely
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            RecentGrabWindowHours = 24
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .GetRecentlyGrabbedMovieIdsAsync(radarrInstance, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("boom"));

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: no search was attempted for the instance
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_GrabHistoryReadCanceled_PropagatesCancellation()
    {
        // Arrange: the history read is canceled, the exception must propagate instead of being swallowed
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            RecentGrabWindowHours = 24
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        using CancellationTokenSource cts = new();
        _radarrClient
            .GetRecentlyGrabbedMovieIdsAsync(radarrInstance, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                cts.Cancel();
                return Task.FromException<HashSet<long>>(new OperationCanceledException(cts.Token));
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act & assert
        await Should.ThrowAsync<OperationCanceledException>(() => sut.ExecuteAsync(cts.Token));

        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_RecentGrabWindow_PassesCancellationTokenToGrabHistoryRead()
    {
        // Arrange: the token passed to ExecuteAsync must reach the grab history read
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            RecentGrabWindowHours = 24
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([]));

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();
        using CancellationTokenSource cts = new();

        // Act
        await sut.ExecuteAsync(cts.Token);

        // Assert
        await _radarrClient.Received(1)
            .GetRecentlyGrabbedMovieIdsAsync(radarrInstance, Arg.Any<DateTimeOffset>(), cts.Token);
    }

    [Fact]
    public async Task ExecuteAsync_RecentGrabWindow_ReadsHistorySinceNowMinusWindowHours()
    {
        // Arrange: the window is read relative to the time provider's current time
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            RecentGrabWindowHours = 12
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([]));
        StubRadarrWanted(radarrInstance, []);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        DateTimeOffset expectedSince = _fixture.TimeProvider.GetUtcNow().AddHours(-12);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        await _radarrClient.Received(1)
            .GetRecentlyGrabbedMovieIdsAsync(radarrInstance, Arg.Is<DateTimeOffset>(d => d == expectedSince), Arg.Any<CancellationToken>());
    }

    #endregion

    #region SeekerCycle Persistence

    [Fact]
    public async Task ExecuteAsync_Radarr_NoCycleRow_CreatesOneStartingAtEarliestHistory()
    {
        // Arrange: the config points at a cycle with existing history but no SeekerCycle row yet
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();
        var now = _fixture.TimeProvider.GetUtcNow();
        var earliest = now.AddDays(-10);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId
        });

        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 1,
            ItemType = InstanceType.Radarr,
            CycleId = currentCycleId,
            LastSearchedAt = earliest,
            ItemTitle = "Movie 1"
        });
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 2,
            ItemType = InstanceType.Radarr,
            CycleId = currentCycleId,
            LastSearchedAt = now.AddDays(-5),
            ItemTitle = "Movie 2"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Movie 3", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Movie 3", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: a cycle row now exists, starting at the earliest history row, with both pre-existing searches plus the one just triggered
        var cycle = await _fixture.EventsContext.SeekerCycles
            .FirstOrDefaultAsync(c => c.ArrInstanceId == radarrInstance.Id && !c.IsDryRun);
        cycle.ShouldNotBeNull();
        cycle.Id.ShouldBe(currentCycleId);
        cycle.StartedAt.ShouldBe(earliest);
        cycle.SearchedUnits.ShouldBe(3);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_NoCycleRowAndNoHistory_CreatesOneStartingNow()
    {
        // Arrange: the config points at a cycle with no SeekerCycle row and no history at all
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();
        var now = _fixture.TimeProvider.GetUtcNow();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId
        });
        await _fixture.DataContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: the new cycle row starts now and counts only the search just triggered
        var cycle = await _fixture.EventsContext.SeekerCycles
            .FirstOrDefaultAsync(c => c.ArrInstanceId == radarrInstance.Id && !c.IsDryRun);
        cycle.ShouldNotBeNull();
        cycle.Id.ShouldBe(currentCycleId);
        cycle.StartedAt.ShouldBe(now);
        cycle.SearchedUnits.ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_StaleOpenCycle_CompletesFromItsNewestEvent()
    {
        // Arrange: a stale open cycle (not the config's current one) has a search event; it should be closed using that event's timestamp
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();
        var staleCycleId = Guid.NewGuid();
        var now = _fixture.TimeProvider.GetUtcNow();
        var staleStartedAt = now.AddDays(-20);
        var staleEventAt = now.AddDays(-15);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId
        });

        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = staleCycleId,
            ArrInstanceId = radarrInstance.Id,
            StartedAt = staleStartedAt,
            IsDryRun = false
        });
        _fixture.EventsContext.Events.Add(new Cleanuparr.Persistence.Models.Events.AppEvent
        {
            EventType = EventType.SearchTriggered,
            Message = "stale cycle search",
            Severity = EventSeverity.Information,
            CycleId = staleCycleId,
            Timestamp = staleEventAt
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: the stale cycle closed using its newest event's timestamp
        var staleCycle = await _fixture.EventsContext.SeekerCycles.FirstAsync(c => c.Id == staleCycleId);
        staleCycle.CompletedAt.ShouldBe(staleEventAt);
        staleCycle.CompletionReason.ShouldBe(SeekerCycleCompletionReason.Completed);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_StaleOpenCycleWithNoEvents_CompletesUsingItsStartedAt()
    {
        // Arrange: a stale open cycle has no search events at all; it should close using its own StartedAt
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();
        var staleCycleId = Guid.NewGuid();
        var now = _fixture.TimeProvider.GetUtcNow();
        var staleStartedAt = now.AddDays(-20);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId
        });

        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = staleCycleId,
            ArrInstanceId = radarrInstance.Id,
            StartedAt = staleStartedAt,
            IsDryRun = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: the stale cycle closed using its own StartedAt, having no events to read from
        var staleCycle = await _fixture.EventsContext.SeekerCycles.FirstAsync(c => c.Id == staleCycleId);
        staleCycle.CompletedAt.ShouldBe(staleStartedAt);
        staleCycle.CompletionReason.ShouldBe(SeekerCycleCompletionReason.Completed);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_Search_UpdatesEligibleNowAndRemainingUnits()
    {
        // Arrange: three eligible movies, one of them already queued; the queued one is counted in EligibleNow but excluded from RemainingUnits
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId
        });

        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = currentCycleId,
            ArrInstanceId = radarrInstance.Id,
            StartedAt = _fixture.TimeProvider.GetUtcNow(),
            IsDryRun = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        QueueRecord[] queuedRecords =
        [
            new() { Id = 1, Title = "Movie 3", DownloadId = "hash1", Protocol = "torrent", SizeLeft = 1000, MovieId = 3, TrackedDownloadState = "downloading" }
        ];
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(queuedRecords.ToList());

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Movie 3", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 3, Title = "Movie 3", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        await mockArrClient.Received(1).SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        var cycle = await _fixture.EventsContext.SeekerCycles.FirstAsync(c => c.Id == currentCycleId);
        cycle.SearchedUnits.ShouldBe(1);
        cycle.EligibleNow.ShouldBe(3);
        cycle.RemainingUnits.ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_EligibleNow_CountsSeasonsNotSeries()
    {
        // Arrange: a single series with two eligible seasons
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Series Ten", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 20, EpisodeFileCount = 10 } }
            ]));

        var pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 100, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false },
            new SearchableEpisode { Id = 101, SeriesId = 10, SeasonNumber = 2, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        var cycle = await _fixture.EventsContext.SeekerCycles
            .FirstAsync(c => c.ArrInstanceId == sonarrInstance.Id && !c.IsDryRun);
        cycle.EligibleNow.ShouldBe(2);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_CycleLifecycle_CompletesWaitsThenOpensNextCycle()
    {
        // Arrange: a cycle that already searched every eligible movie
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var firstCycleId = Guid.NewGuid();
        var now = _fixture.TimeProvider.GetUtcNow();
        var firstCycleStartedAt = now.AddDays(-2);

        var instanceConfig = new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = firstCycleId,
            MinCycleTimeDays = 7
        };
        _fixture.DataContext.SeekerInstanceConfigs.Add(instanceConfig);

        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = firstCycleId,
            ArrInstanceId = radarrInstance.Id,
            StartedAt = firstCycleStartedAt,
            EligibleAtStart = 2,
            EligibleNow = 2,
            SearchedUnits = 2,
            IsDryRun = false
        });

        foreach (long movieId in new[] { 1L, 2L })
        {
            _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
            {
                ArrInstanceId = radarrInstance.Id,
                ExternalItemId = movieId,
                ItemType = InstanceType.Radarr,
                CycleId = firstCycleId,
                LastSearchedAt = firstCycleStartedAt,
                ItemTitle = $"Movie {movieId}"
            });
        }
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        List<SearchableMovie> movies =
        [
            new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] },
            new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, HasFile = false, Tags = [] }
        ];
        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable(movies));
        StubRadarrWanted(radarrInstance, movies);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        // Act 1: MinCycleTimeDays has not elapsed yet: the cycle completes but no new one opens
        await CreateSut().ExecuteAsync();

        // Assert 1
        await mockArrClient.DidNotReceive().SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        var reloadedConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .FirstAsync(s => s.ArrInstanceId == radarrInstance.Id);
        reloadedConfig.CurrentCycleId.ShouldBe(firstCycleId);

        var firstCycle = await _fixture.EventsContext.SeekerCycles.FirstAsync(c => c.Id == firstCycleId);
        firstCycle.CompletedAt.ShouldNotBeNull();
        firstCycle.CompletionReason.ShouldBe(SeekerCycleCompletionReason.Completed);

        // Act 2: MinCycleTimeDays has now elapsed: a new cycle opens and a search happens
        _fixture.TimeProvider.Advance(TimeSpan.FromDays(8));
        await CreateSut().ExecuteAsync();

        // Assert 2
        await mockArrClient.Received(1).SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        reloadedConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .FirstAsync(s => s.ArrInstanceId == radarrInstance.Id);
        reloadedConfig.CurrentCycleId.ShouldNotBe(firstCycleId);

        var newCycle = await _fixture.EventsContext.SeekerCycles
            .FirstAsync(c => c.Id == reloadedConfig.CurrentCycleId);
        newCycle.EligibleAtStart.ShouldBe(2);
        newCycle.CompletedAt.ShouldBeNull();
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_EmptyCycle_NeverCompletes()
    {
        // Arrange: an open cycle with zero searches and nothing eligible in the library
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId
        });

        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = currentCycleId,
            ArrInstanceId = radarrInstance.Id,
            StartedAt = _fixture.TimeProvider.GetUtcNow(),
            SearchedUnits = 0,
            IsDryRun = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([]));
        StubRadarrWanted(radarrInstance, []);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: the empty cycle stays open
        await mockArrClient.DidNotReceive().SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());
        await _fixture.EventPublisher.DidNotReceive()
            .PublishSeekerCycleCompleted(Arg.Any<SeekerCycle>(), Arg.Any<string>());

        var cycle = await _fixture.EventsContext.SeekerCycles.FirstAsync(c => c.Id == currentCycleId);
        cycle.CompletedAt.ShouldBeNull();
        cycle.CompletionReason.ShouldBeNull();
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_IdleCycleBecomesEligible_WaitsFullMinCycleTimeFromFirstSearch()
    {
        // Arrange: cycle idle for 8 days, then one movie becomes eligible
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        Guid currentCycleId = Guid.NewGuid();
        DateTimeOffset cycleStartedAt = _fixture.TimeProvider.GetUtcNow().AddDays(-8);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId,
            MinCycleTimeDays = 7
        });

        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = currentCycleId,
            ArrInstanceId = radarrInstance.Id,
            StartedAt = cycleStartedAt,
            SearchedUnits = 0,
            IsDryRun = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        List<SearchableMovie> movies =
        [
            new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
        ];
        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable(movies));
        StubRadarrWanted(radarrInstance, movies);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        // Act: the first search restarts the cycle clock
        await CreateSut().ExecuteAsync();

        // Assert
        await mockArrClient.Received(1).SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        SeekerInstanceConfig reloadedConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .FirstAsync(s => s.ArrInstanceId == radarrInstance.Id);
        reloadedConfig.CurrentCycleId.ShouldBe(currentCycleId);

        // Act: one day later
        _fixture.TimeProvider.Advance(TimeSpan.FromDays(1));
        await CreateSut().ExecuteAsync();

        // Assert
        await mockArrClient.Received(1).SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        reloadedConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .FirstAsync(s => s.ArrInstanceId == radarrInstance.Id);
        reloadedConfig.CurrentCycleId.ShouldBe(currentCycleId);

        int cycleCount = await _fixture.EventsContext.SeekerCycles
            .CountAsync(c => c.ArrInstanceId == radarrInstance.Id);
        cycleCount.ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_DryRun_OpensOwnCycle_LeavesLiveCycleAndRowUntouched()
    {
        // Arrange: a live cycle row and a live history row for the same movie already exist
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var liveCycleId = Guid.NewGuid();
        var now = _fixture.TimeProvider.GetUtcNow();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = liveCycleId
        });

        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = liveCycleId,
            ArrInstanceId = radarrInstance.Id,
            StartedAt = now,
            SearchedUnits = 0,
            IsDryRun = false
        });
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 1,
            ItemType = InstanceType.Radarr,
            CycleId = liveCycleId,
            LastSearchedAt = now,
            ItemTitle = "Movie 1",
            IsDryRun = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        // Act: a dry run searches the same movie
        _dryRunInterceptor.IsDryRunEnabled().Returns(true);
        await CreateSut().ExecuteAsync();

        // Assert: a new dry cycle was opened, distinct from the live one
        var dryCycle = await _fixture.EventsContext.SeekerCycles
            .FirstAsync(c => c.ArrInstanceId == radarrInstance.Id && c.IsDryRun);
        dryCycle.Id.ShouldNotBe(liveCycleId);

        var liveCycle = await _fixture.EventsContext.SeekerCycles.FirstAsync(c => c.Id == liveCycleId);
        liveCycle.SearchedUnits.ShouldBe(0);
        liveCycle.CompletedAt.ShouldBeNull();

        var instanceConfig = await _fixture.DataContext.SeekerInstanceConfigs
            .FirstAsync(s => s.ArrInstanceId == radarrInstance.Id);
        instanceConfig.CurrentCycleId.ShouldBe(liveCycleId);

        var historyRows = await _fixture.EventsContext.SeekerHistory
            .Where(h => h.ArrInstanceId == radarrInstance.Id && h.ExternalItemId == 1)
            .ToListAsync();
        historyRows.Count.ShouldBe(2);
        historyRows.ShouldContain(h => !h.IsDryRun && h.CycleId == liveCycleId);
        historyRows.ShouldContain(h => h.IsDryRun && h.CycleId == dryCycle.Id);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_SearchInNewCycle_ReusesExistingHistoryRow()
    {
        // Arrange: the movie was already searched once in an older cycle
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var oldCycleId = Guid.NewGuid();
        var newCycleId = Guid.NewGuid();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = newCycleId
        });

        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = newCycleId,
            ArrInstanceId = radarrInstance.Id,
            StartedAt = _fixture.TimeProvider.GetUtcNow(),
            IsDryRun = false
        });
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 1,
            ItemType = InstanceType.Radarr,
            CycleId = oldCycleId,
            LastSearchedAt = _fixture.TimeProvider.GetUtcNow().AddDays(-10),
            ItemTitle = "Movie 1",
            SearchCount = 1,
            LastOutcome = SeekerSearchOutcome.Grabbed
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: the single history row moved to the new cycle instead of a second row being created
        var historyRows = await _fixture.EventsContext.SeekerHistory
            .Where(h => h.ArrInstanceId == radarrInstance.Id && h.ExternalItemId == 1)
            .ToListAsync();
        historyRows.Count.ShouldBe(1);
        historyRows[0].CycleId.ShouldBe(newCycleId);
        historyRows[0].SearchCount.ShouldBe(2);
        historyRows[0].LastOutcome.ShouldBeNull();
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_LiveRun_ReclaimsDryCycleRowWithSameId()
    {
        // Arrange: the migration left an all-dry cycle row under the live CurrentCycleId
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId
        });

        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = currentCycleId,
            ArrInstanceId = radarrInstance.Id,
            StartedAt = _fixture.TimeProvider.GetUtcNow().AddDays(-10),
            CompletedAt = _fixture.TimeProvider.GetUtcNow().AddDays(-5),
            CompletionReason = SeekerCycleCompletionReason.Completed,
            SearchedUnits = 3,
            GrabbedUnits = 1,
            IsDryRun = true
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: no PK collision, the row is reclaimed as a fresh live cycle, and the search dispatched
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        List<SeekerCycle> cycles = await _fixture.EventsContext.SeekerCycles
            .Where(c => c.Id == currentCycleId)
            .ToListAsync();
        cycles.Count.ShouldBe(1);
        cycles[0].IsDryRun.ShouldBeFalse();
        cycles[0].SearchedUnits.ShouldBe(1);
        cycles[0].GrabbedUnits.ShouldBe(0);
        cycles[0].CompletedAt.ShouldBeNull();
        cycles[0].CompletionReason.ShouldBeNull();
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_SearchDuringWait_ClearsCompletion()
    {
        // Arrange: the cycle already completed and is within MinCycleTimeDays, but a new item became eligible
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId,
            MinCycleTimeDays = 7
        });

        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = currentCycleId,
            ArrInstanceId = radarrInstance.Id,
            StartedAt = _fixture.TimeProvider.GetUtcNow().AddDays(-2),
            CompletedAt = _fixture.TimeProvider.GetUtcNow().AddDays(-1),
            CompletionReason = SeekerCycleCompletionReason.Completed,
            SearchedUnits = 1,
            IsDryRun = false
        });
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 1,
            ItemType = InstanceType.Radarr,
            CycleId = currentCycleId,
            LastSearchedAt = _fixture.TimeProvider.GetUtcNow().AddDays(-1),
            ItemTitle = "Movie 1"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        // Movie 1 was already searched; Movie 2 just became eligible
        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: the new item got searched, and the cycle is no longer marked complete
        await mockArrClient.Received(1)
            .SearchItemAsync(radarrInstance, Arg.Is<SearchItem>(s => s.Id == 2));

        var cycle = await _fixture.EventsContext.SeekerCycles.FirstAsync(c => c.Id == currentCycleId);
        cycle.CompletedAt.ShouldBeNull();
        cycle.CompletionReason.ShouldBeNull();
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_AllCandidatesQueued_CompletesCycleWithPriorSearches()
    {
        // Arrange: the cycle already searched 2 movies, and the only remaining candidate is in the queue
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId
        });

        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = currentCycleId,
            ArrInstanceId = radarrInstance.Id,
            StartedAt = _fixture.TimeProvider.GetUtcNow(),
            SearchedUnits = 2,
            IsDryRun = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        // The only eligible movie is already in the queue
        QueueRecord[] queuedRecords =
        [
            new() { Id = 1, Title = "Movie 1 Download", DownloadId = "hash1", Protocol = "torrent", SizeLeft = 1000, MovieId = 1, TrackedDownloadState = "downloading" }
        ];
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(queuedRecords.ToList());

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] }
            ]);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: nothing to search, but the cycle with prior searches is marked complete
        await mockArrClient.DidNotReceive().SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        var cycle = await _fixture.EventsContext.SeekerCycles.FirstAsync(c => c.Id == currentCycleId);
        cycle.CompletedAt.ShouldNotBeNull();
        cycle.CompletionReason.ShouldBe(SeekerCycleCompletionReason.Completed);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_CycleCompletes_PublishesCycleCompletedOnlyOnce()
    {
        // Arrange: the cycle searched 2 movies and the only remaining candidate is in the queue
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        Guid currentCycleId = Guid.NewGuid();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId,
            MinCycleTimeDays = 7
        });

        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = currentCycleId,
            ArrInstanceId = radarrInstance.Id,
            StartedAt = _fixture.TimeProvider.GetUtcNow(),
            SearchedUnits = 2,
            IsDryRun = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        QueueRecord[] queuedRecords =
        [
            new() { Id = 1, Title = "Movie 1 Download", DownloadId = "hash1", Protocol = "torrent", SizeLeft = 1000, MovieId = 1, TrackedDownloadState = "downloading" }
        ];
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(queuedRecords.ToList());

        List<SearchableMovie> movies =
        [
            new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, Tags = [] }
        ];
        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable(movies));
        StubRadarrWanted(radarrInstance, movies);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        // Act 1: the cycle completes
        await CreateSut().ExecuteAsync();

        // Assert 1
        await _fixture.EventPublisher.Received(1)
            .PublishSeekerCycleCompleted(Arg.Is<SeekerCycle>(c => c.Id == currentCycleId), Arg.Any<string>());

        // Act 2: a later run while the instance waits for MinCycleTimeDays
        await CreateSut().ExecuteAsync();

        // Assert 2
        await _fixture.EventPublisher.Received(1)
            .PublishSeekerCycleCompleted(Arg.Any<SeekerCycle>(), Arg.Any<string>());
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_AllSeasonsQueued_CompletesCycleWithPriorSearches()
    {
        // Arrange: the cycle already searched a season, and the only remaining candidate season is in the queue
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        var sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId,
            SonarrSearchMode = SonarrSearchMode.Season
        });

        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = currentCycleId,
            ArrInstanceId = sonarrInstance.Id,
            StartedAt = _fixture.TimeProvider.GetUtcNow(),
            SearchedUnits = 1,
            IsDryRun = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        // Season 1 of series 10 is the only eligible season, and it's already in the queue
        QueueRecord[] queuedRecords =
        [
            new() { Id = 1, Title = "Series Episode", DownloadId = "hash1", Protocol = "torrent", SizeLeft = 1000, SeriesId = 10, SeasonNumber = 1, TrackedDownloadState = "downloading" }
        ];
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(queuedRecords.ToList());

        _sonarrClient
            .StreamAllSeriesAsync(Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], Statistics = new SeriesStatistics { EpisodeCount = 20, EpisodeFileCount = 10 } }
            ]));

        var pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 100, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: nothing to search, but the cycle with prior searches is marked complete
        await mockArrClient.DidNotReceive().SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());

        var cycle = await _fixture.EventsContext.SeekerCycles.FirstAsync(c => c.Id == currentCycleId);
        cycle.CompletedAt.ShouldNotBeNull();
        cycle.CompletionReason.ShouldBe(SeekerCycleCompletionReason.Completed);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_ReclaimedDryCycle_RebuildsSearchedUnitsFromLiveHistory()
    {
        // Arrange: the config's current cycle row is still a dry cycle, but live SeekerHistory rows already carry its id (upgrade path)
        var config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        var radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        var currentCycleId = Guid.NewGuid();
        var now = _fixture.TimeProvider.GetUtcNow();
        var earliest = now.AddDays(-10);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId,
            MinCycleTimeDays = 30
        });

        _fixture.EventsContext.SeekerCycles.Add(new SeekerCycle
        {
            Id = currentCycleId,
            ArrInstanceId = radarrInstance.Id,
            StartedAt = now,
            IsDryRun = true
        });

        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 1,
            ItemType = InstanceType.Radarr,
            CycleId = currentCycleId,
            LastSearchedAt = earliest,
            ItemTitle = "Movie 1"
        });
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = radarrInstance.Id,
            ExternalItemId = 2,
            ItemType = InstanceType.Radarr,
            CycleId = currentCycleId,
            LastSearchedAt = now.AddDays(-5),
            ItemTitle = "Movie 2"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        // Both eligible movies were already searched in the reclaimed cycle, so nothing new gets searched
        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] },
                new SearchableMovie { Id = 2, Title = "Movie 2", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: MinCycleTimeDays holds the completed cycle open, so no new cycle searches
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>());

        // the cycle was reclaimed as live and its SearchedUnits/StartedAt rebuilt from the live history, letting it complete
        var cycle = await _fixture.EventsContext.SeekerCycles.FirstAsync(c => c.Id == currentCycleId);
        cycle.IsDryRun.ShouldBeFalse();
        cycle.SearchedUnits.ShouldBe(2);
        cycle.StartedAt.ShouldBe(earliest);
        cycle.CompletedAt.ShouldNotBeNull();
        cycle.CompletionReason.ShouldBe(SeekerCycleCompletionReason.Completed);
    }

    #endregion

    #region Content kinds and episode units

    [Fact]
    public async Task ExecuteAsync_Sonarr_SeasonZeroEpisode_CreatesEpisodeSearchWithSpecialKind()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], SeriesType = "standard" }
            ]));

        DateTime pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 200, SeriesId = 10, SeasonNumber = 0, EpisodeNumber = 5, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.SearchType.ShouldBe(SeriesSearchType.Episode);
        capturedSearchItem.Id.ShouldBe(200);
        capturedSearchItem.SeriesId.ShouldBe(10);

        await _fixture.EventPublisher.Received(1)
            .PublishSearchTriggered(
                Arg.Any<string>(),
                SeekerSearchType.Proactive,
                Arg.Any<SeekerSearchReason>(),
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                SeekerContentKind.Special);

        SeekerHistory? history = await _fixture.EventsContext.SeekerHistory
            .FirstOrDefaultAsync(h => h.ArrInstanceId == sonarrInstance.Id);
        history.ShouldNotBeNull();
        history.SeasonNumber.ShouldBe(0);
        history.EpisodeId.ShouldBe(200);
        history.ContentKind.ShouldBe(SeekerContentKind.Special);

        SeekerCommandTracker? tracker = await _fixture.EventsContext.SeekerCommandTrackers
            .FirstOrDefaultAsync(t => t.ArrInstanceId == sonarrInstance.Id);
        tracker.ShouldNotBeNull();
        tracker.EpisodeId.ShouldBe(200);
        tracker.SeasonNumber.ShouldBe(0);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_LegacySeasonZeroHistory_StillSearchesSpecial()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);
        Guid currentCycleId = Guid.NewGuid();
        DateTime now = _fixture.TimeProvider.GetUtcNow().UtcDateTime;

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = currentCycleId,
        });
        await _fixture.DataContext.SaveChangesAsync();

        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = sonarrInstance.Id,
            ExternalItemId = 10,
            ItemType = InstanceType.Sonarr,
            SeasonNumber = 0,
            EpisodeId = 0,
            CycleId = currentCycleId,
            LastSearchedAt = now,
            ItemTitle = "Test Series Specials",
        });
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], SeriesType = "standard" }
            ]));

        DateTime pastDate = now.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 200, SeriesId = 10, SeasonNumber = 0, EpisodeNumber = 5, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.SearchType.ShouldBe(SeriesSearchType.Episode);
        capturedSearchItem.Id.ShouldBe(200);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_TwoSpecials_PicksEarliestAirDateFirstThenTheOther()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], SeriesType = "standard" }
            ]));

        DateTimeOffset now = _fixture.TimeProvider.GetUtcNow();
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 201, SeriesId = 10, SeasonNumber = 0, EpisodeNumber = 1, Monitored = true, AirDateUtc = now.AddDays(-10), HasFile = false },
            new SearchableEpisode { Id = 202, SeriesId = 10, SeasonNumber = 0, EpisodeNumber = 2, Monitored = true, AirDateUtc = now.AddDays(-5), HasFile = false }
        ]);

        List<SeriesSearchItem> capturedItems = [];
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedItems.Add((SeriesSearchItem)ci.ArgAt<SearchItem>(1));
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();
        await sut.ExecuteAsync();

        // Assert
        capturedItems.Count.ShouldBe(2);
        capturedItems[0].Id.ShouldBe(201);
        capturedItems[1].Id.ShouldBe(202);
        capturedItems.ShouldAllBe(i => i.SearchType == SeriesSearchType.Episode);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_AnimeSeasonFullyAired_CreatesSeasonSearchWithAnimeKind()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Anime Series", Status = "continuing", Monitored = true, Tags = [], SeriesType = "anime" }
            ]));

        DateTime pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 301, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        _sonarrClient
            .GetEpisodesAsync(Arg.Is<ArrInstance>(a => a.Id == sonarrInstance.Id), 10, Arg.Any<CancellationToken>())
            .Returns(
            [
                new SearchableEpisode { Id = 301, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, AirDateUtc = pastDate, HasFile = false },
                new SearchableEpisode { Id = 302, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 2, AirDateUtc = pastDate.AddDays(1), HasFile = true }
            ]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.SearchType.ShouldBe(SeriesSearchType.Season);
        capturedSearchItem.Id.ShouldBe(1);
        capturedSearchItem.SeriesId.ShouldBe(10);

        await _sonarrClient.Received(1)
            .GetEpisodesAsync(Arg.Is<ArrInstance>(a => a.Id == sonarrInstance.Id), 10, Arg.Any<CancellationToken>());

        await _fixture.EventPublisher.Received(1)
            .PublishSearchTriggered(
                Arg.Any<string>(),
                SeekerSearchType.Proactive,
                Arg.Any<SeekerSearchReason>(),
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                SeekerContentKind.Anime);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_AnimeSeasonLastEpisodeAirsWithin24Hours_CreatesSeasonSearch()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Anime Series", Status = "continuing", Monitored = true, Tags = [], SeriesType = "anime" }
            ]));

        DateTimeOffset now = _fixture.TimeProvider.GetUtcNow();
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 401, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = now.AddDays(-10), HasFile = false }
        ]);

        _sonarrClient
            .GetEpisodesAsync(Arg.Is<ArrInstance>(a => a.Id == sonarrInstance.Id), 10, Arg.Any<CancellationToken>())
            .Returns(
            [
                new SearchableEpisode { Id = 401, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, AirDateUtc = now.AddDays(-10), HasFile = false },
                new SearchableEpisode { Id = 402, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 2, AirDateUtc = now.AddHours(12), HasFile = false }
            ]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.SearchType.ShouldBe(SeriesSearchType.Season);
        capturedSearchItem.Id.ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_AnimeSeasonWithEpisodeDaysOut_CreatesEpisodeSearch()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Anime Series", Status = "continuing", Monitored = true, Tags = [], SeriesType = "anime" }
            ]));

        DateTimeOffset now = _fixture.TimeProvider.GetUtcNow();
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 501, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = now.AddDays(-10), HasFile = false }
        ]);

        _sonarrClient
            .GetEpisodesAsync(Arg.Is<ArrInstance>(a => a.Id == sonarrInstance.Id), 10, Arg.Any<CancellationToken>())
            .Returns(
            [
                new SearchableEpisode { Id = 501, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, AirDateUtc = now.AddDays(-10), HasFile = false },
                new SearchableEpisode { Id = 502, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 2, AirDateUtc = now.AddDays(3), HasFile = false }
            ]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.SearchType.ShouldBe(SeriesSearchType.Episode);
        capturedSearchItem.Id.ShouldBe(501);
        capturedSearchItem.SeriesId.ShouldBe(10);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_AnimeSeasonWithEpisodeMissingAirDate_CreatesEpisodeSearch()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Anime Series", Status = "continuing", Monitored = true, Tags = [], SeriesType = "anime" }
            ]));

        DateTime pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 601, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        _sonarrClient
            .GetEpisodesAsync(Arg.Is<ArrInstance>(a => a.Id == sonarrInstance.Id), 10, Arg.Any<CancellationToken>())
            .Returns(
            [
                new SearchableEpisode { Id = 601, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, AirDateUtc = pastDate, HasFile = false },
                new SearchableEpisode { Id = 602, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 2, AirDateUtc = null, HasFile = false }
            ]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.SearchType.ShouldBe(SeriesSearchType.Episode);
        capturedSearchItem.Id.ShouldBe(601);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_AnimeEpisodesFetchFails_FallsBackToEpisodeSearch()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Anime Series", Status = "continuing", Monitored = true, Tags = [], SeriesType = "anime" }
            ]));

        DateTime pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 701, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        _sonarrClient
            .GetEpisodesAsync(Arg.Is<ArrInstance>(a => a.Id == sonarrInstance.Id), 10, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<List<SearchableEpisode>>(new HttpRequestException("boom")));

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.SearchType.ShouldBe(SeriesSearchType.Episode);
        capturedSearchItem.Id.ShouldBe(701);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_PropagatesCancellationFromAnimeEpisodesFetch()
    {
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Anime Series", Status = "continuing", Monitored = true, Tags = [], SeriesType = "anime" }
            ]));

        DateTime pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 801, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        using CancellationTokenSource cts = new();
        _sonarrClient
            .GetEpisodesAsync(Arg.Is<ArrInstance>(a => a.Id == sonarrInstance.Id), 10, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                cts.Cancel();
                return Task.FromException<List<SearchableEpisode>>(new OperationCanceledException(cts.Token));
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        await Should.ThrowAsync<OperationCanceledException>(() => sut.ExecuteAsync(cts.Token));
    }

    [Theory]
    [InlineData("daily", SeekerContentKind.Daily)]
    [InlineData("standard", SeekerContentKind.Standard)]
    public async Task ExecuteAsync_Sonarr_NonAnimeSeriesTypes_CreateSeasonSearchWithMatchingKind(
        string seriesType, SeekerContentKind expectedKind)
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            SonarrSearchMode = SonarrSearchMode.Season
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], SeriesType = seriesType }
            ]));

        DateTime pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 800, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.SearchType.ShouldBe(SeriesSearchType.Season);
        capturedSearchItem.Id.ShouldBe(1);

        await _fixture.EventPublisher.Received(1)
            .PublishSearchTriggered(
                Arg.Any<string>(),
                SeekerSearchType.Proactive,
                Arg.Any<SeekerSearchReason>(),
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                expectedKind);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_SeasonAlreadySearchedThisCycle_IsNotSearchedAgain()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);
        Guid cycleId = Guid.NewGuid();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = cycleId
        });

        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = sonarrInstance.Id,
            ExternalItemId = 10,
            ItemType = InstanceType.Sonarr,
            SeasonNumber = 1,
            EpisodeId = 0,
            ContentKind = SeekerContentKind.Standard,
            CycleId = cycleId,
            LastSearchedAt = _fixture.TimeProvider.GetUtcNow(),
            ItemTitle = "Test Series S01"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], SeriesType = "standard" }
            ]));

        DateTime pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 1101, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        await mockArrClient.DidNotReceive()
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());

        SeekerCycle cycle = await _fixture.EventsContext.SeekerCycles.FirstAsync(c => c.Id == cycleId);
        cycle.CompletedAt.ShouldNotBeNull();
        cycle.CompletionReason.ShouldBe(SeekerCycleCompletionReason.Completed);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_SeasonWithOneEpisodeAlreadySearched_SearchesTheOtherByEpisode()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);
        Guid cycleId = Guid.NewGuid();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = cycleId
        });

        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = sonarrInstance.Id,
            ExternalItemId = 10,
            ItemType = InstanceType.Sonarr,
            SeasonNumber = 1,
            EpisodeId = 1201,
            ContentKind = SeekerContentKind.Standard,
            CycleId = cycleId,
            LastSearchedAt = _fixture.TimeProvider.GetUtcNow(),
            ItemTitle = "Test Series S01E01"
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], SeriesType = "standard" }
            ]));

        DateTime pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 1201, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false },
            new SearchableEpisode { Id = 1202, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 2, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.SearchType.ShouldBe(SeriesSearchType.Episode);
        capturedSearchItem.Id.ShouldBe(1202);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_QueuedSpecialEpisode_SkipsOnlyThatSpecial()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        QueueRecord[] queuedRecords =
        [
            new() { Id = 1, Title = "Special 1", DownloadId = "hash1", Protocol = "torrent", SizeLeft = 1000, SeriesId = 10, SeasonNumber = 0, EpisodeId = 1301, TrackedDownloadState = "downloading" }
        ];
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(queuedRecords.ToList());

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], SeriesType = "standard" }
            ]));

        DateTime pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 1301, SeriesId = 10, SeasonNumber = 0, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false },
            new SearchableEpisode { Id = 1302, SeriesId = 10, SeasonNumber = 0, EpisodeNumber = 2, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        await mockArrClient.Received(1)
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.Id.ShouldBe(1302);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_RecentlyGrabbedSpecialEpisode_SkipsOnlyThatEpisode()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .GetRecentlyGrabbedEpisodesAsync(Arg.Any<ArrInstance>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<(long SeriesId, long SeasonNumber, long EpisodeId)> { (10, 0, 1401) });

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], SeriesType = "standard" }
            ]));

        DateTime pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 1401, SeriesId = 10, SeasonNumber = 0, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false },
            new SearchableEpisode { Id = 1402, SeriesId = 10, SeasonNumber = 0, EpisodeNumber = 2, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                capturedSearchItem = ci.ArgAt<SearchItem>(1) as SeriesSearchItem;
                return 100L;
            });

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        await mockArrClient.Received(1)
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.Id.ShouldBe(1402);
    }

    [Fact]
    public async Task ExecuteAsync_Sonarr_MixedSeasonAndSpecialUnits_UpdatesEligibleNowAndRemainingUnits()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        ArrInstance sonarrInstance = TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);
        Guid cycleId = Guid.NewGuid();

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = sonarrInstance.Id,
            ArrInstance = sonarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = cycleId,
            SonarrSearchMode = SonarrSearchMode.Season
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _sonarrClient
            .StreamAllSeriesAsync(sonarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 10, Title = "Test Series", Status = "continuing", Monitored = true, Tags = [], SeriesType = "standard" }
            ]));

        DateTime pastDate = _fixture.TimeProvider.GetUtcNow().UtcDateTime.AddDays(-30);
        StubSonarrWanted(sonarrInstance,
        [
            new SearchableEpisode { Id = 1501, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false },
            new SearchableEpisode { Id = 1502, SeriesId = 10, SeasonNumber = 1, EpisodeNumber = 2, Monitored = true, AirDateUtc = pastDate, HasFile = false },
            new SearchableEpisode { Id = 1601, SeriesId = 10, SeasonNumber = 0, EpisodeNumber = 1, Monitored = true, AirDateUtc = pastDate, HasFile = false },
            new SearchableEpisode { Id = 1602, SeriesId = 10, SeasonNumber = 0, EpisodeNumber = 2, Monitored = true, AirDateUtc = pastDate, HasFile = false }
        ]);

        mockArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Sonarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        await mockArrClient.Received(1)
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>());

        SeekerCycle cycle = await _fixture.EventsContext.SeekerCycles.FirstAsync(c => c.Id == cycleId);
        cycle.EligibleNow.ShouldBe(3);
        cycle.RemainingUnits.ShouldBe(2);
    }

    [Fact]
    public async Task ExecuteAsync_Radarr_ProactiveSearch_PublishesNullContentKind()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        ArrInstance radarrInstance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = radarrInstance.Id,
            ArrInstance = radarrInstance,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();

        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _radarrClient
            .StreamAllMoviesAsync(radarrInstance, Arg.Any<CancellationToken>())
            .Returns(ToAsyncEnumerable<SearchableMovie>([
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]));
        StubRadarrWanted(radarrInstance, [
                new SearchableMovie { Id = 1, Title = "Movie 1", Status = "released", Monitored = true, HasFile = false, Tags = [] }
            ]);

        mockArrClient
            .SearchItemAsync(radarrInstance, Arg.Any<SearchItem>())
            .Returns(100L);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Radarr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        await _fixture.EventPublisher.Received(1)
            .PublishSearchTriggered(
                "Movie 1",
                SeekerSearchType.Proactive,
                Arg.Any<SeekerSearchReason>(),
                Arg.Any<Guid?>(),
                Arg.Any<bool?>(),
                null);
    }

    [Fact]
    public async Task ExecuteAsync_WhisparrV3_ProactiveSearch_SearchesWithAPlainMovieSearchItem()
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        ArrInstance whisparrInstance = TestDataContextFactory.AddWhisparrInstance(_fixture.DataContext, version: 3);
        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = whisparrInstance.Id,
            ArrInstance = whisparrInstance,
            Enabled = true,
            MonitoredOnly = false
        });
        await _fixture.DataContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        List<SearchableMovie> movies =
        [
            new SearchableMovie { Id = 7, Title = "Movie 7", Status = "released", Monitored = true, HasFile = false, Tags = [] }
        ];
        _whisparrV3Client
            .StreamAllMoviesAsync(whisparrInstance, Arg.Any<CancellationToken>())
            .Returns(_ => ToAsyncEnumerable<SearchableMovie>(movies));
        _whisparrV3Client
            .GetMissingMoviesAsync(Arg.Any<ArrInstance>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(movies);
        _whisparrV3Client
            .GetCutoffUnmetMoviesAsync(Arg.Any<ArrInstance>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns([]);
        _whisparrV3Client
            .GetAllTagsAsync(Arg.Any<ArrInstance>())
            .Returns([]);
        _whisparrV3Client
            .GetRecentlyGrabbedMovieIdsAsync(Arg.Any<ArrInstance>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns([]);

        SearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(whisparrInstance, Arg.Do<SearchItem>(item => capturedSearchItem = item))
            .Returns(42L);
        _fixture.ArrClientFactory
            .GetClient(InstanceType.Whisparr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.ShouldNotBeOfType<SeriesSearchItem>();
        capturedSearchItem.Id.ShouldBe(7);

        SeekerHistory history = await _fixture.EventsContext.SeekerHistory
            .SingleAsync(h => h.ArrInstanceId == whisparrInstance.Id);
        history.ItemType.ShouldBe(InstanceType.Whisparr);
        history.ExternalItemId.ShouldBe(7);

        SeekerCommandTracker tracker = await _fixture.EventsContext.SeekerCommandTrackers
            .SingleAsync(t => t.ArrInstanceId == whisparrInstance.Id);
        tracker.CommandId.ShouldBe(42L);
        tracker.ExternalItemId.ShouldBe(7);
    }

    [Theory]
    [InlineData(2, 0, SeriesSearchType.Season, 2024)]
    [InlineData(5, 701, SeriesSearchType.Episode, 701)]
    public async Task ExecuteAsync_WhisparrV2_SearchesTheYearOrTheSceneAndRecordsWhisparrHistory(
        int scenesInYear, long expectedEpisodeId, SeriesSearchType expectedSearchType, long expectedSearchId)
    {
        // Arrange
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        ArrInstance whisparrInstance = TestDataContextFactory.AddWhisparrInstance(_fixture.DataContext, version: 2);
        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = whisparrInstance.Id,
            ArrInstance = whisparrInstance,
            Enabled = true,
        });
        await _fixture.DataContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        SeriesSeason year = new()
        {
            SeasonNumber = 2024,
            Monitored = true,
            Statistics = new SeasonStatistics { EpisodeCount = scenesInYear, TotalEpisodeCount = scenesInYear },
        };
        _whisparrV2Client
            .StreamAllSeriesAsync(whisparrInstance, Arg.Any<CancellationToken>())
            .Returns(_ => ToAsyncEnumerable<SearchableSeries>([
                new SearchableSeries { Id = 70, Title = "Site", Status = "continuing", Monitored = true, Tags = [], Seasons = [year] }
            ]));
        DateTimeOffset releaseDate = _fixture.TimeProvider.GetUtcNow().AddDays(-30);
        _whisparrV2Client
            .GetMissingEpisodesAsync(Arg.Any<ArrInstance>(), true, Arg.Any<CancellationToken>())
            .Returns([
                new SearchableEpisode { Id = 701, SeriesId = 70, SeasonNumber = 2024, Monitored = true, AirDateUtc = releaseDate },
                new SearchableEpisode { Id = 702, SeriesId = 70, SeasonNumber = 2024, Monitored = true, AirDateUtc = releaseDate.AddDays(1) },
            ]);
        _whisparrV2Client
            .GetMissingEpisodesAsync(Arg.Any<ArrInstance>(), false, Arg.Any<CancellationToken>())
            .Returns([]);
        _whisparrV2Client
            .GetCutoffUnmetEpisodesAsync(Arg.Any<ArrInstance>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns([]);
        _whisparrV2Client
            .GetAllTagsAsync(Arg.Any<ArrInstance>())
            .Returns([]);
        _whisparrV2Client
            .GetRecentlyGrabbedEpisodesAsync(Arg.Any<ArrInstance>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns([]);

        SeriesSearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(whisparrInstance, Arg.Do<SearchItem>(item => capturedSearchItem = item as SeriesSearchItem))
            .Returns(42L);
        _fixture.ArrClientFactory
            .GetClient(InstanceType.Whisparr, Arg.Any<float>())
            .Returns(mockArrClient);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        await mockArrClient.Received(1).SearchItemAsync(whisparrInstance, Arg.Any<SearchItem>());
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.SearchType.ShouldBe(expectedSearchType);
        capturedSearchItem.Id.ShouldBe(expectedSearchId);
        capturedSearchItem.SeriesId.ShouldBe(70);
        _sonarrClient.ReceivedCalls().ShouldBeEmpty();

        SeekerHistory history = await _fixture.EventsContext.SeekerHistory
            .SingleAsync(h => h.ArrInstanceId == whisparrInstance.Id);
        history.ItemType.ShouldBe(InstanceType.Whisparr);
        history.ExternalItemId.ShouldBe(70);
        history.SeasonNumber.ShouldBe(2024);
        history.EpisodeId.ShouldBe(expectedEpisodeId);
    }

    private async Task<(ArrInstance Instance, IArrClient ArrClient)> SetUpLidarrProactiveAsync()
    {
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        ArrInstance lidarrInstance = TestDataContextFactory.AddLidarrInstance(_fixture.DataContext);
        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = lidarrInstance.Id,
            ArrInstance = lidarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = Guid.NewGuid(),
        });
        await _fixture.DataContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        List<SearchableArtist> artists = [new SearchableArtist { Id = 5, ArtistName = "Artist 5", Monitored = true }];
        List<SearchableAlbum> albums =
        [
            new SearchableAlbum { Id = 77, Title = "Album 77", ArtistId = 5, Monitored = true },
        ];
        _lidarrClient
            .StreamAllArtistsAsync(lidarrInstance, Arg.Any<CancellationToken>())
            .Returns(_ => ToAsyncEnumerable<SearchableArtist>(artists));
        _lidarrClient
            .GetMissingAlbumsAsync(Arg.Any<ArrInstance>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(albums);
        _lidarrClient
            .GetCutoffUnmetAlbumsAsync(Arg.Any<ArrInstance>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns([]);
        _lidarrClient
            .GetAllTagsAsync(Arg.Any<ArrInstance>())
            .Returns([]);
        _lidarrClient
            .GetRecentlyGrabbedAlbumIdsAsync(Arg.Any<ArrInstance>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Lidarr, Arg.Any<float>())
            .Returns(mockArrClient);

        return (lidarrInstance, mockArrClient);
    }

    [Fact]
    public async Task ExecuteAsync_Lidarr_ProactiveSearch_SearchesTheAlbumAndTracksArtistAndAlbum()
    {
        // Arrange
        (ArrInstance lidarrInstance, IArrClient mockArrClient) = await SetUpLidarrProactiveAsync();
        SearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(lidarrInstance, Arg.Do<SearchItem>(item => capturedSearchItem = item))
            .Returns(42L);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.ShouldNotBeOfType<SeriesSearchItem>();
        capturedSearchItem.Id.ShouldBe(77);

        SeekerHistory history = await _fixture.EventsContext.SeekerHistory
            .SingleAsync(h => h.ArrInstanceId == lidarrInstance.Id);
        history.ItemType.ShouldBe(InstanceType.Lidarr);
        history.ExternalItemId.ShouldBe(5);
        history.SeasonNumber.ShouldBe(0);
        history.EpisodeId.ShouldBe(77);
        history.ItemTitle.ShouldBe("Artist 5 - Album 77");

        SeekerCommandTracker tracker = await _fixture.EventsContext.SeekerCommandTrackers
            .SingleAsync(t => t.ArrInstanceId == lidarrInstance.Id);
        tracker.CommandId.ShouldBe(42L);
        tracker.ExternalItemId.ShouldBe(5);
        tracker.SeasonNumber.ShouldBe(0);
        tracker.EpisodeId.ShouldBe(77);
        _sonarrClient.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_Lidarr_CleansUpHistoryOfArtistsOutsideTheLibrary()
    {
        // Arrange
        (ArrInstance lidarrInstance, IArrClient mockArrClient) = await SetUpLidarrProactiveAsync();
        Guid cycleId = (await _fixture.DataContext.SeekerInstanceConfigs
            .SingleAsync(c => c.ArrInstanceId == lidarrInstance.Id)).CurrentCycleId;
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = lidarrInstance.Id,
            ExternalItemId = 99,
            ItemType = InstanceType.Lidarr,
            EpisodeId = 990,
            CycleId = cycleId,
            LastSearchedAt = DateTime.UtcNow.AddDays(-5),
            ItemTitle = "Deleted Artist - Album",
        });
        await _fixture.EventsContext.SaveChangesAsync();
        mockArrClient
            .SearchItemAsync(lidarrInstance, Arg.Any<SearchItem>())
            .Returns(42L);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        (await _fixture.EventsContext.SeekerHistory.AnyAsync(h => h.ExternalItemId == 99)).ShouldBeFalse();
        (await _fixture.EventsContext.SeekerHistory.AnyAsync(h => h.ExternalItemId == 5)).ShouldBeTrue();
    }

    private async Task<(ArrInstance Instance, IArrClient ArrClient)> SetUpChaptarrProactiveAsync()
    {
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        await _fixture.DataContext.SaveChangesAsync();

        ArrInstance chaptarrInstance = TestDataContextFactory.AddChaptarrInstance(_fixture.DataContext);
        _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
        {
            ArrInstanceId = chaptarrInstance.Id,
            ArrInstance = chaptarrInstance,
            Enabled = true,
            MonitoredOnly = false,
            CurrentCycleId = Guid.NewGuid(),
        });
        await _fixture.DataContext.SaveChangesAsync();

        IArrClient mockArrClient = Substitute.For<IArrClient>();
        _fixture.ArrQueueReader
            .ReadAllAsync(mockArrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns([]);

        List<SearchableAuthor> authors = [new SearchableAuthor { Id = 5, AuthorName = "Author 5", Monitored = true }];
        List<SearchableBook> books =
        [
            new SearchableBook { Id = 77, Title = "Book 77", AuthorId = 5, Monitored = true, MediaType = ChaptarrMediaType.Audiobook },
        ];
        _chaptarrClient
            .StreamAllAuthorsAsync(chaptarrInstance, Arg.Any<CancellationToken>())
            .Returns(_ => ToAsyncEnumerable<SearchableAuthor>(authors));
        _chaptarrClient
            .GetMissingBooksAsync(Arg.Any<ArrInstance>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(books);
        _chaptarrClient
            .GetCutoffUnmetBooksAsync(Arg.Any<ArrInstance>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns([]);
        _chaptarrClient
            .GetAllTagsAsync(Arg.Any<ArrInstance>())
            .Returns([]);
        _chaptarrClient
            .GetRecentlyGrabbedBookIdsAsync(Arg.Any<ArrInstance>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns([]);

        _fixture.ArrClientFactory
            .GetClient(InstanceType.Chaptarr, Arg.Any<float>())
            .Returns(mockArrClient);

        return (chaptarrInstance, mockArrClient);
    }

    [Fact]
    public async Task ExecuteAsync_Chaptarr_ProactiveSearch_SearchesTheBookAndTracksAuthorAndBook()
    {
        // Arrange
        (ArrInstance chaptarrInstance, IArrClient mockArrClient) = await SetUpChaptarrProactiveAsync();
        SearchItem? capturedSearchItem = null;
        mockArrClient
            .SearchItemAsync(chaptarrInstance, Arg.Do<SearchItem>(item => capturedSearchItem = item))
            .Returns(42L);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        capturedSearchItem.ShouldNotBeNull();
        capturedSearchItem.ShouldNotBeOfType<SeriesSearchItem>();
        capturedSearchItem.Id.ShouldBe(77);

        SeekerHistory history = await _fixture.EventsContext.SeekerHistory
            .SingleAsync(h => h.ArrInstanceId == chaptarrInstance.Id);
        history.ItemType.ShouldBe(InstanceType.Chaptarr);
        history.ExternalItemId.ShouldBe(5);
        history.SeasonNumber.ShouldBe(0);
        history.EpisodeId.ShouldBe(77);
        history.ItemTitle.ShouldBe("Author 5 - Book 77 (Audiobook)");

        SeekerCommandTracker tracker = await _fixture.EventsContext.SeekerCommandTrackers
            .SingleAsync(t => t.ArrInstanceId == chaptarrInstance.Id);
        tracker.CommandId.ShouldBe(42L);
        tracker.ExternalItemId.ShouldBe(5);
        tracker.SeasonNumber.ShouldBe(0);
        tracker.EpisodeId.ShouldBe(77);
        _sonarrClient.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_Chaptarr_CleansUpHistoryOfAuthorsOutsideTheLibrary()
    {
        // Arrange
        (ArrInstance chaptarrInstance, IArrClient mockArrClient) = await SetUpChaptarrProactiveAsync();
        Guid cycleId = (await _fixture.DataContext.SeekerInstanceConfigs
            .SingleAsync(c => c.ArrInstanceId == chaptarrInstance.Id)).CurrentCycleId;
        _fixture.EventsContext.SeekerHistory.Add(new SeekerHistory
        {
            ArrInstanceId = chaptarrInstance.Id,
            ExternalItemId = 99,
            ItemType = InstanceType.Chaptarr,
            EpisodeId = 990,
            CycleId = cycleId,
            LastSearchedAt = DateTime.UtcNow.AddDays(-5),
            ItemTitle = "Deleted Author - Book",
        });
        await _fixture.EventsContext.SaveChangesAsync();
        mockArrClient
            .SearchItemAsync(chaptarrInstance, Arg.Any<SearchItem>())
            .Returns(42L);

        SeekerJob sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert
        (await _fixture.EventsContext.SeekerHistory.AnyAsync(h => h.ExternalItemId == 99)).ShouldBeFalse();
        (await _fixture.EventsContext.SeekerHistory.AnyAsync(h => h.ExternalItemId == 5)).ShouldBeTrue();
    }

    #endregion

    #region Cancellation Tests

    private async Task<(List<ArrInstance> Instances, IArrClient ArrClient)> ArrangeTwoRadarrInstancesAsync()
    {
        SeekerConfig config = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        config.SearchEnabled = true;
        config.ProactiveSearchEnabled = true;
        config.UseRoundRobin = false;
        config.QuietHoursEnabled = false;

        ArrInstance first = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext, "http://radarr1:7878");
        ArrInstance second = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext, "http://radarr2:7878");
        List<ArrInstance> instances = [first, second];
        foreach (ArrInstance instance in instances)
        {
            _fixture.DataContext.SeekerInstanceConfigs.Add(new SeekerInstanceConfig
            {
                ArrInstanceId = instance.Id,
                ArrInstance = instance,
                Enabled = true,
                MonitoredOnly = true
            });
        }
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        IArrClient arrClient = Substitute.For<IArrClient>();
        _fixture.ArrQueueReader.ReadAllAsync(arrClient, Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>()).Returns([]);
        _fixture.ArrClientFactory.GetClient(InstanceType.Radarr, Arg.Any<float>()).Returns(arrClient);

        foreach (ArrInstance instance in instances)
        {
            List<SearchableMovie> movies =
            [
                new SearchableMovie { Id = 1, Title = $"Movie {instance.Name}", Status = "released", Monitored = true, Tags = [] }
            ];
            _radarrClient
                .StreamAllMoviesAsync(Arg.Is<ArrInstance>(a => a.Id == instance.Id), Arg.Any<CancellationToken>())
                .Returns(ToAsyncEnumerable(movies));
            StubRadarrWanted(instance, movies);
        }

        return (instances, arrClient);
    }

    [Fact]
    public async Task ExecuteAsync_CancelledDuringFirstInstance_CompletesFirstAndSkipsSecond()
    {
        (List<ArrInstance> instances, IArrClient arrClient) = await ArrangeTwoRadarrInstancesAsync();
        using CancellationTokenSource cts = new();
        List<ArrInstance> searched = [];

        arrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                searched.Add(ci.ArgAt<ArrInstance>(0));
                cts.Cancel();
                return Task.FromResult<long?>(100L);
            });

        await Should.ThrowAsync<OperationCanceledException>(() => CreateSut().ExecuteAsync(cts.Token));

        searched.Count.ShouldBe(1);
        (await _fixture.EventsContext.SeekerHistory.CountAsync()).ShouldBe(1);
        (await _fixture.EventsContext.SeekerCommandTrackers.CountAsync()).ShouldBe(1);
        await arrClient.DidNotReceive().SearchItemAsync(
            Arg.Is<ArrInstance>(a => a.Id == instances.Single(i => i.Id != searched[0].Id).Id),
            Arg.Any<SearchItem>());
    }

    [Fact]
    public async Task ExecuteAsync_TimeoutOnFirstInstance_StillProcessesSecond()
    {
        (List<ArrInstance> instances, IArrClient arrClient) = await ArrangeTwoRadarrInstancesAsync();
        List<ArrInstance> searched = [];
        ArrInstance failed = instances[0];

        arrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(ci =>
            {
                ArrInstance instance = ci.ArgAt<ArrInstance>(0);
                searched.Add(instance);
                if (instance.Id == failed.Id)
                {
                    return Task.FromException<long?>(new TaskCanceledException("http timeout"));
                }

                return Task.FromResult<long?>(100L);
            });

        await CreateSut().ExecuteAsync();

        searched.Count.ShouldBe(2);
        (await _fixture.EventsContext.SeekerHistory.CountAsync()).ShouldBe(1);
        (await _fixture.EventsContext.SeekerCommandTrackers.CountAsync()).ShouldBe(1);
    }

    #endregion
}
