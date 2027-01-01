using System.Net;
using Cleanuparr.Domain.Entities.Arr;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Arr.Interfaces;
using Cleanuparr.Infrastructure.Features.ItemStriker;
using Cleanuparr.Infrastructure.Features.Seeker;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Cleanuparr.Persistence.Models.State;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;
using Xunit;
using SeekerJob = Cleanuparr.Infrastructure.Features.Jobs.Seeker;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs.Integration;

[Collection(IntegrationTestCollection.Name)]
public class SeekerIntegrationTests : IDisposable
{
    private readonly IntegrationTestFixture _fixture;

    public SeekerIntegrationTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
    }

    public void Dispose()
    {
        Striker.RecurringHashes.Clear();
    }

    private SeekerJob CreateSut()
    {
        var environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns("Development");

        return new SeekerJob(
            Substitute.For<ILogger<SeekerJob>>(),
            _fixture.DataContext,
            _fixture.EventsContext,
            _fixture.ArrClientFactory,
            _fixture.ArrQueueReader,
            _fixture.EventPublisher,
            _fixture.DryRunInterceptor,
            environment,
            _fixture.TimeProvider,
            _fixture.StatusNotifier,
            new SeekerCycleLock(),
            new SeekerUnitEvaluator(
                Substitute.For<ILogger<SeekerUnitEvaluator>>(),
                _fixture.EventsContext,
                Substitute.For<IRadarrClient>(),
                Substitute.For<ISonarrClient>(),
                Substitute.For<ILidarrClient>(),
                Substitute.For<IChaptarrClient>(),
                Substitute.For<ISportarrClient>(),
                Substitute.For<IWhisparrV2Client>(),
                Substitute.For<IWhisparrV3Client>(),
                _fixture.TimeProvider));
    }

    [Fact]
    public async Task ReplacementSearch_TriggersSearch_SavesEvent_SendsNotification_DequesItem()
    {
        // Arrange
        var instance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        // Add a replacement search item to the queue
        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = instance.Id,
            ItemId = 42,
            Title = "Test.Movie.2024.1080p",
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        // Mock arr client to return command IDs on search
        _fixture.ArrClient.SearchItemAsync(Arg.Any<Cleanuparr.Persistence.Models.Configuration.Arr.ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(100L);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: Full SearchTriggered event property verification
        var events = await _fixture.EventsContext.Events.ToListAsync();
        events.Count.ShouldBe(1);

        var searchEvent = events.First(e => e.EventType == EventType.SearchTriggered);
        searchEvent.Message.ShouldBe("Search triggered for Test.Movie.2024.1080p");
        searchEvent.Severity.ShouldBe(EventSeverity.Information);
        searchEvent.JobRunId.ShouldBe(_fixture.JobRunId);
        searchEvent.ArrInstanceId.ShouldBe(instance.Id);
        searchEvent.DownloadClientId.ShouldBeNull();
        searchEvent.IsDryRun.ShouldBe(false);
        searchEvent.SearchStatus.ShouldBe(SearchCommandStatus.Pending);
        searchEvent.CompletedAt.ShouldBeNull();
        searchEvent.CycleId.ShouldBeNull();
        searchEvent.StrikeId.ShouldBeNull();
        searchEvent.TrackingId.ShouldBeNull();

        // Assert: search fields were populated on the event
        searchEvent.SearchType.ShouldBe(SeekerSearchType.Replacement);
        searchEvent.SearchReason.ShouldBe(SeekerSearchReason.Replacement);
        searchEvent.ItemTitle.ShouldBe("Test.Movie.2024.1080p");
        searchEvent.GrabbedItems.ShouldBeEmpty();

        // Assert: Notification was sent
        await _fixture.NotificationPublisher.Received(1).NotifySearchTriggered(
            "Test.Movie.2024.1080p",
            SeekerSearchType.Replacement,
            SeekerSearchReason.Replacement);

        // Assert: Item was dequeued from SearchQueue
        var remainingItems = await _fixture.EventsContext.SearchQueue.CountAsync();
        remainingItems.ShouldBe(0);

        // Assert: Command tracker was saved for monitoring
        var trackers = await _fixture.EventsContext.SeekerCommandTrackers.ToListAsync();
        trackers.Count.ShouldBe(1);
        trackers[0].CommandId.ShouldBe(100L);
    }

    [Fact]
    public async Task SearchDisabled_DoesNothing()
    {
        // Arrange
        var seekerConfig = await _fixture.DataContext.SeekerConfigs.FirstAsync();
        seekerConfig.SearchEnabled = false;
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        // Add a search queue item that should NOT be processed
        var instance = await _fixture.DataContext.ArrInstances.FirstAsync();
        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = instance.Id,
            ItemId = 99,
            Title = "Should.Not.Search",
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: No search triggered, no events, no notifications
        await _fixture.ArrClient.DidNotReceive().SearchItemAsync(
            Arg.Any<Cleanuparr.Persistence.Models.Configuration.Arr.ArrInstance>(),
            Arg.Any<SearchItem>());

        var events = await _fixture.EventsContext.Events.ToListAsync();
        events.ShouldBeEmpty();

        await _fixture.NotificationPublisher.DidNotReceive().NotifySearchTriggered(
            Arg.Any<string>(), Arg.Any<SeekerSearchType>(), Arg.Any<SeekerSearchReason>());

        // Item should still be in the queue (not processed)
        var remainingItems = await _fixture.EventsContext.SearchQueue.CountAsync();
        remainingItems.ShouldBe(1);
    }

    [Fact]
    public async Task DryRun_TriggersSearch_AndDequeuesDryRunItem()
    {
        // Arrange
        _fixture.DryRunInterceptor.IsDryRunEnabled().Returns(true);

        var instance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);

        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = instance.Id,
            ItemId = 55,
            Title = "DryRun.Movie.2024",
            IsDryRun = true,
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        _fixture.ArrClient.SearchItemAsync(
            Arg.Any<Cleanuparr.Persistence.Models.Configuration.Arr.ArrInstance>(),
            Arg.Any<SearchItem>())
            .Returns(200L);

        var sut = CreateSut();

        // Act
        await sut.ExecuteAsync();

        // Assert: Full SearchTriggered event with IsDryRun = true
        var events = await _fixture.EventsContext.Events.ToListAsync();
        events.Count.ShouldBe(1);

        var searchEvent = events.First(e => e.EventType == EventType.SearchTriggered);
        searchEvent.Message.ShouldBe("Search triggered for DryRun.Movie.2024");
        searchEvent.Severity.ShouldBe(EventSeverity.Information);
        searchEvent.JobRunId.ShouldBe(_fixture.JobRunId);
        searchEvent.ArrInstanceId.ShouldBe(instance.Id);
        searchEvent.IsDryRun.ShouldBe(true);
        searchEvent.SearchStatus.ShouldBeNull();
        searchEvent.CompletedAt.ShouldBeNull();
        searchEvent.CycleId.ShouldBeNull();
        searchEvent.StrikeId.ShouldBeNull();

        // Assert: search fields were populated on the event
        searchEvent.ItemTitle.ShouldBe("DryRun.Movie.2024");
        searchEvent.SearchType.ShouldBe(SeekerSearchType.Replacement);
        searchEvent.SearchReason.ShouldBe(SeekerSearchReason.Replacement);
        searchEvent.GrabbedItems.ShouldBeEmpty();

        // Assert: Dry run item was dequeued
        var remainingItems = await _fixture.EventsContext.SearchQueue.CountAsync();
        remainingItems.ShouldBe(0);

        // Assert: No command tracker saved (dry run)
        var trackers = await _fixture.EventsContext.SeekerCommandTrackers.ToListAsync();
        trackers.ShouldBeEmpty();
    }

    [Fact]
    public async Task ReplacementSearch_RowAddedDuringSearch_SurvivesAndIsSearchedOnNextRun()
    {
        ArrInstance instance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = instance.Id,
            ItemId = 42,
            Title = "Original Movie",
        });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        bool added = false;
        _fixture.ArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(_ =>
            {
                if (!added)
                {
                    added = true;
                    _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
                    {
                        ArrInstanceId = instance.Id,
                        ItemId = 42,
                        Title = "Late Movie",
                    });
                    _fixture.EventsContext.SaveChanges();
                }

                return Task.FromResult<long?>(100L);
            });

        SeekerJob sut = CreateSut();

        await sut.ExecuteAsync();

        List<SearchQueueItem> remaining = await _fixture.EventsContext.SearchQueue.ToListAsync();
        remaining.Count.ShouldBe(1);
        remaining[0].Title.ShouldBe("Late Movie");

        await sut.ExecuteAsync();

        await _fixture.ArrClient.Received(2)
            .SearchItemAsync(instance, Arg.Any<SearchItem>());
        (await _fixture.EventsContext.SearchQueue.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task ReplacementSearch_RemovesWaitingDuplicatesAndKeepsRowAddedDuringSearch()
    {
        ArrInstance instance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
        {
            ArrInstanceId = instance.Id,
            ItemId = 42,
            Title = "Original Movie",
        });
        _fixture.EventsContext.SearchQueue.AddRange(
            Enumerable.Range(0, 250).Select(index => new SearchQueueItem
            {
                ArrInstanceId = instance.Id,
                ItemId = 42,
                Title = $"Duplicate {index}",
            }));
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        _fixture.ArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(_ =>
            {
                _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
                {
                    ArrInstanceId = instance.Id,
                    ItemId = 42,
                    Title = "Late Movie",
                });
                _fixture.EventsContext.SaveChanges();
                return Task.FromResult<long?>(100L);
            });

        SeekerJob sut = CreateSut();

        await sut.ExecuteAsync();

        List<SearchQueueItem> remaining = await _fixture.EventsContext.SearchQueue.ToListAsync();
        remaining.Count.ShouldBe(1);
        remaining[0].Title.ShouldBe("Late Movie");
    }

    [Fact]
    public async Task ReplacementSearch_WhenSearchFails_RemovesWaitingDuplicatesAndKeepsRowAddedDuringSearch()
    {
        ArrInstance instance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        _fixture.EventsContext.SearchQueue.AddRange(
            new SearchQueueItem
            {
                ArrInstanceId = instance.Id,
                ItemId = 42,
                Title = "Original Movie",
            },
            new SearchQueueItem
            {
                ArrInstanceId = instance.Id,
                ItemId = 42,
                Title = "Waiting Movie",
            });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        _fixture.ArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(_ =>
            {
                _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
                {
                    ArrInstanceId = instance.Id,
                    ItemId = 42,
                    Title = "Late Movie",
                });
                _fixture.EventsContext.SaveChanges();
                return Task.FromException<long?>(new HttpRequestException("arr down", null, HttpStatusCode.NotFound));
            });

        SeekerJob sut = CreateSut();

        await sut.ExecuteAsync();

        List<SearchQueueItem> remaining = await _fixture.EventsContext.SearchQueue.ToListAsync();
        remaining.Count.ShouldBe(1);
        remaining[0].Title.ShouldBe("Late Movie");
        (await _fixture.EventsContext.Events.CountAsync(e => e.EventType == EventType.SearchTriggered)).ShouldBe(0);
    }

    [Fact]
    public async Task ReplacementSearch_DryRun_RemovesOnlyDryRunRowsAndKeepsRowAddedDuringSearch()
    {
        _fixture.DryRunInterceptor.IsDryRunEnabled().Returns(true);

        ArrInstance instance = TestDataContextFactory.AddRadarrInstance(_fixture.DataContext);
        _fixture.EventsContext.SearchQueue.AddRange(
            new SearchQueueItem
            {
                ArrInstanceId = instance.Id,
                ItemId = 42,
                Title = "Dry Run Movie",
                IsDryRun = true,
            },
            new SearchQueueItem
            {
                ArrInstanceId = instance.Id,
                ItemId = 42,
                Title = "Dry Run Waiting Movie",
                IsDryRun = true,
            },
            new SearchQueueItem
            {
                ArrInstanceId = instance.Id,
                ItemId = 42,
                Title = "Normal Movie",
            });
        await _fixture.DataContext.SaveChangesAsync();
        await _fixture.EventsContext.SaveChangesAsync();

        _fixture.ArrClient
            .SearchItemAsync(Arg.Any<ArrInstance>(), Arg.Any<SearchItem>())
            .Returns(_ =>
            {
                _fixture.EventsContext.SearchQueue.Add(new SearchQueueItem
                {
                    ArrInstanceId = instance.Id,
                    ItemId = 42,
                    Title = "Late Dry Run Movie",
                    IsDryRun = true,
                });
                _fixture.EventsContext.SaveChanges();
                return Task.FromResult<long?>(100L);
            });

        SeekerJob sut = CreateSut();

        await sut.ExecuteAsync();

        List<SearchQueueItem> remaining = await _fixture.EventsContext.SearchQueue.ToListAsync();
        remaining.Count.ShouldBe(2);
        remaining.ShouldContain(item => item.Title == "Normal Movie");
        remaining.ShouldContain(item => item.Title == "Late Dry Run Movie");
    }
}
