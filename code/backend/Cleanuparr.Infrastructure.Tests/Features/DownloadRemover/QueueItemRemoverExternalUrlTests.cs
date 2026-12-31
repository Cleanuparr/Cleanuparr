using Cleanuparr.Domain.Entities.Arr;
using Cleanuparr.Domain.Entities.Arr.Queue;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Events.Interfaces;
using Cleanuparr.Infrastructure.Features.Arr.Interfaces;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadRemover;
using Cleanuparr.Infrastructure.Features.DownloadRemover.Models;
using Cleanuparr.Infrastructure.Features.LazyLibrarian;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadRemover;

public sealed class QueueItemRemoverExternalUrlTests : IDisposable
{
    private readonly DataContext _dataContext = TestDataContextFactory.Create(seedData: false);
    private readonly EventsContext _eventsContext = TestDataContextFactory.CreateEvents();

    public void Dispose()
    {
        _dataContext.Dispose();
        _eventsContext.Dispose();
    }

    [Theory]
    [InlineData(null, null, "http://sonarr:8989/", "http://client:8080/")]
    [InlineData("https://arr.example.com", "https://client.example.com", "https://arr.example.com/", "https://client.example.com/")]
    public async Task RemoveQueueItemAsync_UsesExternalOrInternalUrlsInContext(
        string? arrExternalUrl,
        string? clientExternalUrl,
        string expectedArrUrl,
        string expectedClientUrl)
    {
        IArrClient arrClient = Substitute.For<IArrClient>();
        arrClient
            .DeleteQueueItemAsync(
                Arg.Any<ArrInstance>(),
                Arg.Any<QueueRecord>(),
                Arg.Any<bool>(),
                Arg.Any<bool>(),
                Arg.Any<DeleteReason>())
            .Returns(true);
        IArrClientFactory arrClientFactory = Substitute.For<IArrClientFactory>();
        arrClientFactory.GetClient(InstanceType.Sonarr, Arg.Any<float>()).Returns(arrClient);

        Uri? capturedArrUrl = null;
        Uri? capturedClientUrl = null;
        IEventPublisher eventPublisher = Substitute.For<IEventPublisher>();
        eventPublisher
            .When(publisher => publisher.PublishQueueItemDeleted(Arg.Any<bool>(), Arg.Any<DeleteReason>()))
            .Do(_ =>
            {
                capturedArrUrl = ContextProvider.Get<Uri>(ContextProvider.Keys.ArrInstanceUrl);
                capturedClientUrl = ContextProvider.Get<Uri>(ContextProvider.Keys.DownloadClientUrl);
            });

        using MemoryCache cache = new(new MemoryCacheOptions());
        QueueItemRemover remover = new(
            Substitute.For<ILogger<QueueItemRemover>>(),
            cache,
            arrClientFactory,
            eventPublisher,
            _eventsContext,
            _dataContext,
            Substitute.For<ILazyLibrarianService>(),
            Substitute.For<IDryRunInterceptor>());

        ArrInstance instance = new()
        {
            Id = Guid.NewGuid(),
            Name = "Sonarr",
            Url = new Uri("http://sonarr:8989"),
            ExternalUrl = arrExternalUrl is null ? null : new Uri(arrExternalUrl),
            ApiKey = "key",
            ArrConfig = new ArrConfig { Type = InstanceType.Sonarr },
        };
        DownloadClientConfig downloadClient = new()
        {
            Id = Guid.NewGuid(),
            Name = "qBittorrent",
            TypeName = DownloadClientTypeName.qBittorrent,
            Type = DownloadClientType.Torrent,
            Host = new Uri("http://client:8080"),
            ExternalUrl = clientExternalUrl is null ? null : new Uri(clientExternalUrl),
        };
        QueueRecord record = new()
        {
            Id = 1,
            Title = "Test Item",
            DownloadId = "hash1",
            Protocol = "torrent",
            SeriesId = 1,
            EpisodeId = 1,
        };
        ArrRemovalTarget target = new()
        {
            Record = record,
            SearchItem = new SeriesSearchItem { Id = 1, SeriesId = 1, SearchType = SeriesSearchType.Episode },
            RemoveFromClient = true,
        };
        QueueItemRemoveRequest request = new()
        {
            Instance = instance,
            Target = target,
            DeleteReason = DeleteReason.Stalled,
            JobRunId = Guid.NewGuid(),
            SkipSearch = true,
            DownloadClient = downloadClient,
            IsDryRun = false,
        };

        await remover.RemoveQueueItemAsync(request);

        capturedArrUrl.ShouldBe(new Uri(expectedArrUrl));
        capturedClientUrl.ShouldBe(new Uri(expectedClientUrl));
    }
}
