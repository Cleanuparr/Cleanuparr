using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.LazyLibrarian;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.ItemStriker;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Infrastructure.Services;
using Cleanuparr.Infrastructure.Services.Interfaces;
using Cleanuparr.Infrastructure.Features.LazyLibrarian;
using Cleanuparr.Infrastructure.Features.MalwareBlocker;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Cleanuparr.Persistence.Models.Configuration.MalwareBlocker;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.LazyLibrarian;

public class LazyLibrarianJobEvaluatorTests
{
    private readonly ILazyLibrarianService _lazyLibrarianService = Substitute.For<ILazyLibrarianService>();
    private readonly ArrInstance _instance = new()
    {
        Name = "lazylibrarian",
        Url = new Uri("http://localhost:5299"),
        ApiKey = "api-key",
    };

    private LazyLibrarianServiceQC CreateQueueCleanerEvaluator() =>
        new(Substitute.For<ILogger<LazyLibrarianServiceQC>>(), _lazyLibrarianService, CreateQueueCheckService());

    private static QueueCheckService CreateQueueCheckService() =>
        new(Substitute.For<ILogger<QueueCheckService>>(), Substitute.For<IStriker>(), Substitute.For<IQueueRuleEvaluator>(), Substitute.For<IDryRunInterceptor>());

    private LazyLibrarianServiceCB CreateMalwareBlockerEvaluator() =>
        new(Substitute.For<ILogger<LazyLibrarianServiceCB>>(), _lazyLibrarianService, CreateFileBlockingService());

    private static FileBlockingService CreateFileBlockingService() =>
        new(Substitute.For<ILogger<FileBlockingService>>(), Substitute.For<IFilenameEvaluator>(), Substitute.For<IBlocklistProvider>(), Substitute.For<IDryRunInterceptor>());

    private static LazyLibrarianQueueItem CreateItem(string downloadId = "HASH1") => new()
    {
        DownloadId = downloadId,
        Title = "A Book",
        Books = [new LazyLibrarianBookRef { BookId = "OL7353617M", Library = BookLibrary.EBook }],
        Source = LazyLibrarianSource.QBittorrent,
        Origin = LazyLibrarianOrigin.New,
    };

    private static IMockDownloadService CreateClient(DownloadClientType type = DownloadClientType.Torrent)
    {
        IMockDownloadService service = Substitute.For<IMockDownloadService>();
        service.ClientConfig.Returns(new DownloadClientConfig
        {
            Id = Guid.NewGuid(),
            Name = "Test Client",
            Type = type,
            TypeName = DownloadClientTypeName.qBittorrent,
            Enabled = true,
            Host = new Uri("http://localhost:8080"),
        });

        return service;
    }

    private void StubQueue(params LazyLibrarianQueueItem[] items) =>
        _lazyLibrarianService.GetQueueAsync(_instance, Arg.Any<CancellationToken>()).Returns(items);

    [Fact]
    public async Task EvaluateAsync_WithoutATorrentClient_ReturnsNothing()
    {
        // Arrange: an usenet client cannot hold a LazyLibrarian torrent snatch.
        StubQueue(CreateItem());
        IMockDownloadService usenet = CreateClient(DownloadClientType.Usenet);

        // Act
        IReadOnlyList<LazyLibrarianRemovalDecision> decisions =
            await CreateQueueCleanerEvaluator().EvaluateAsync(_instance, [usenet], []);

        // Assert
        decisions.ShouldBeEmpty();
        await usenet.DidNotReceive().FindQueueItemAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>());
    }

    [Fact]
    public async Task EvaluateAsync_QueriesOnlyTheClientMatchingTheItemsProtocol()
    {
        // Arrange: a usenet snatch must never reach a torrent client's capability, and vice versa.
        LazyLibrarianQueueItem usenetItem = CreateItem("HASH1") with { Source = LazyLibrarianSource.Sabnzbd };
        LazyLibrarianQueueItem torrentItem = CreateItem("HASH2");
        StubQueue(usenetItem, torrentItem);

        IMockDownloadService torrentClient = CreateClient(DownloadClientType.Torrent);
        IMockDownloadService usenetClient = CreateClient(DownloadClientType.Usenet);

        torrentClient.FindQueueItemAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(new DecidedLookup(new DownloadCheckResult { Found = false }));
        usenetClient.FindQueueItemAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(new DecidedLookup(new DownloadCheckResult { Found = false }));

        // Act
        await CreateQueueCleanerEvaluator().EvaluateAsync(_instance, [torrentClient, usenetClient], []);

        // Assert
        await torrentClient.Received(1).FindQueueItemAsync("HASH2", Arg.Any<IReadOnlyList<string>>());
        await usenetClient.Received(1).FindQueueItemAsync("HASH1", Arg.Any<IReadOnlyList<string>>());
    }

    [Fact]
    public async Task EvaluateAsync_SkipsAnIgnoredDownload()
    {
        // Arrange
        StubQueue(CreateItem());
        IMockDownloadService client = CreateClient();

        // Act
        IReadOnlyList<LazyLibrarianRemovalDecision> decisions =
            await CreateQueueCleanerEvaluator().EvaluateAsync(_instance, [client], ["hash1"]);

        // Assert
        decisions.ShouldBeEmpty();
        await client.DidNotReceive().FindQueueItemAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>());
    }

    [Fact]
    public async Task EvaluateAsync_WhenNoClientHoldsTheDownload_ReturnsNothing()
    {
        // Arrange
        StubQueue(CreateItem());
        IMockDownloadService client = CreateClient();
        client.FindQueueItemAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(new DecidedLookup(new DownloadCheckResult { Found = false }));

        // Act
        IReadOnlyList<LazyLibrarianRemovalDecision> decisions =
            await CreateQueueCleanerEvaluator().EvaluateAsync(_instance, [client], []);

        // Assert
        decisions.ShouldBeEmpty();
    }

    [Fact]
    public async Task EvaluateAsync_WhenTheClientKeepsTheDownload_ReturnsNothing()
    {
        // Arrange
        StubQueue(CreateItem());
        IMockDownloadService client = CreateClient();
        client.FindQueueItemAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(new DecidedLookup(new DownloadCheckResult { Found = true, ShouldRemove = false }));

        // Act
        IReadOnlyList<LazyLibrarianRemovalDecision> decisions =
            await CreateQueueCleanerEvaluator().EvaluateAsync(_instance, [client], []);

        // Assert
        decisions.ShouldBeEmpty();
    }

    [Fact]
    public async Task EvaluateAsync_AsksTheNextClientWhenOneThrows()
    {
        // Arrange
        StubQueue(CreateItem());
        ITorrentItemWrapper torrent = Substitute.For<ITorrentItemWrapper>();

        IMockDownloadService broken = CreateClient();
        broken.FindQueueItemAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Throws(new Exception("client is down"));

        IMockDownloadService healthy = CreateClient();
        healthy.FindQueueItemAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(new DecidedLookup(new DownloadCheckResult
            {
                Found = true,
                ShouldRemove = true,
                DeleteReason = DeleteReason.Stalled,
                Item = torrent,
            }));

        // Act
        IReadOnlyList<LazyLibrarianRemovalDecision> decisions =
            await CreateQueueCleanerEvaluator().EvaluateAsync(_instance, [broken, healthy], []);

        // Assert
        LazyLibrarianRemovalDecision decision = decisions.ShouldHaveSingleItem();
        decision.DownloadService.ShouldBe(healthy);
        decision.DownloadClient.ShouldBe(healthy.ClientConfig);
        decision.Download.ShouldBe(torrent);
        decision.DeleteReason.ShouldBe(DeleteReason.Stalled);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    public async Task EvaluateAsync_QueueCleaner_HonoursThePrivateTorrentRule(
        bool isPrivate,
        bool deleteFromClient,
        bool expectedRemoveFromClient
    )
    {
        // Arrange
        StubQueue(CreateItem());
        IMockDownloadService client = CreateClient();
        client.FindQueueItemAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(new DecidedLookup(new DownloadCheckResult
            {
                Found = true,
                ShouldRemove = true,
                IsPrivate = isPrivate,
                DeleteFromClient = deleteFromClient,
                Item = Substitute.For<ITorrentItemWrapper>(),
            }));

        // Act
        IReadOnlyList<LazyLibrarianRemovalDecision> decisions =
            await CreateQueueCleanerEvaluator().EvaluateAsync(_instance, [client], []);

        // Assert
        decisions.ShouldHaveSingleItem().RemoveFromClient.ShouldBe(expectedRemoveFromClient);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    public async Task EvaluateAsync_MalwareBlocker_HonoursTheDeletePrivateSetting(
        bool isPrivate,
        bool deletePrivate,
        bool expectedRemoveFromClient
    )
    {
        // Arrange
        ContextProvider.Set(nameof(ContentBlockerConfig), new ContentBlockerConfig { DeletePrivate = deletePrivate });
        StubQueue(CreateItem());

        IMockDownloadService client = CreateClient();
        client.FindForFileBlockingAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(new DecidedFileBlocking(new BlockFilesResult
            {
                Found = true,
                ShouldRemove = true,
                IsPrivate = isPrivate,
                DeleteReason = DeleteReason.AllFilesBlocked,
                Item = Substitute.For<ITorrentItemWrapper>(),
            }));

        // Act
        IReadOnlyList<LazyLibrarianRemovalDecision> decisions =
            await CreateMalwareBlockerEvaluator().EvaluateAsync(_instance, [client], []);

        // Assert
        LazyLibrarianRemovalDecision decision = decisions.ShouldHaveSingleItem();
        decision.RemoveFromClient.ShouldBe(expectedRemoveFromClient);
        decision.DeleteReason.ShouldBe(DeleteReason.AllFilesBlocked);
    }

    [Fact]
    public async Task EvaluateAsync_CancelledAfterFirstDecision_ReturnsFirstDecisionAndStopsEvaluating()
    {
        // Arrange
        StubQueue(CreateItem("HASH1"), CreateItem("HASH2"));
        IMockDownloadService client = CreateClient();
        using CancellationTokenSource cts = new();
        client.FindQueueItemAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(ci =>
            {
                string downloadId = ci.ArgAt<string>(0);
                if (downloadId == "HASH1")
                {
                    cts.Cancel();
                }

                return new DecidedLookup(new DownloadCheckResult
                {
                    Found = true,
                    ShouldRemove = true,
                    DeleteReason = DeleteReason.Stalled,
                    Item = Substitute.For<ITorrentItemWrapper>(),
                });
            });

        // Act
        IReadOnlyList<LazyLibrarianRemovalDecision> decisions =
            await CreateQueueCleanerEvaluator().EvaluateAsync(_instance, [client], [], cts.Token);

        // Assert
        decisions.ShouldHaveSingleItem().Item.DownloadId.ShouldBe("HASH1");
        await client.Received(1).FindQueueItemAsync("HASH1", Arg.Any<IReadOnlyList<string>>());
        await client.DidNotReceive().FindQueueItemAsync("HASH2", Arg.Any<IReadOnlyList<string>>());
    }

    [Fact]
    public async Task EvaluateAsync_EvaluatesEveryQueuedDownload()
    {
        // Arrange
        StubQueue(CreateItem("HASH1"), CreateItem("HASH2"));
        IMockDownloadService client = CreateClient();
        client.FindQueueItemAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(new DecidedLookup(new DownloadCheckResult
            {
                Found = true,
                ShouldRemove = true,
                Item = Substitute.For<ITorrentItemWrapper>(),
            }));

        // Act
        IReadOnlyList<LazyLibrarianRemovalDecision> decisions =
            await CreateQueueCleanerEvaluator().EvaluateAsync(_instance, [client], []);

        // Assert
        decisions.Select(decision => decision.Item.DownloadId).ShouldBe(["HASH1", "HASH2"]);
    }

    [Fact]
    public async Task EvaluateAsync_PendingQueueRead_CancelsWithoutCheckingClients()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<HttpResponseMessage> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeHttpMessageHandler handler = new();
        handler.SetupResponse((_, token) =>
        {
            started.SetResult();
            return pending.Task.WaitAsync(token);
        });
        IHttpClientFactory httpClientFactory = Substitute.For<IHttpClientFactory>();
        httpClientFactory.CreateClient(Arg.Any<string>()).Returns(new HttpClient(handler));
        LazyLibrarianService lazyLibrarianService = new(
            Substitute.For<ILogger<LazyLibrarianService>>(),
            httpClientFactory,
            Substitute.For<IDryRunInterceptor>());
        LazyLibrarianServiceQC evaluator = new(
            Substitute.For<ILogger<LazyLibrarianServiceQC>>(),
            lazyLibrarianService,
            CreateQueueCheckService());
        IMockDownloadService client = CreateClient();

        using CancellationTokenSource cts = new();
        Task<IReadOnlyList<LazyLibrarianRemovalDecision>> evaluate =
            evaluator.EvaluateAsync(_instance, [client], [], cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => evaluate.WaitAsync(TimeSpan.FromSeconds(30)));
        await client.DidNotReceiveWithAnyArgs().FindQueueItemAsync(default!, default);
        await client.DidNotReceiveWithAnyArgs().DeleteDownload(default!, default);
    }
}
