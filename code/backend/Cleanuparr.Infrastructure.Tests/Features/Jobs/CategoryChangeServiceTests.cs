using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Events.Interfaces;
using Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Persistence.Models.Configuration;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs;

public sealed class CategoryChangeServiceTests
{
    public interface IPlainCategoryChange : ICategoryChangeCapable
    {
    }

    public interface ITaggingCategoryChange : ITaggingCapable
    {
    }

    public interface IFloodCategoryChange : IFloodTagsCapable
    {
    }

    private readonly IDryRunInterceptor _dryRunInterceptor;
    private readonly IEventPublisher _eventPublisher;
    private readonly CategoryChangeService _sut;

    public CategoryChangeServiceTests()
    {
        _dryRunInterceptor = Substitute.For<IDryRunInterceptor>();
        _dryRunInterceptor
            .InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .Returns(call => call.Arg<Func<Task>>()());
        _eventPublisher = Substitute.For<IEventPublisher>();
        _sut = new CategoryChangeService(_dryRunInterceptor, _eventPublisher);
    }

    private static T CreateClient<T>(bool usesFloodTags = false) where T : class, ICategoryChangeCapable
    {
        T client = Substitute.For<T>();
        client.ClientConfig.Returns(new DownloadClientConfig
        {
            Id = Guid.NewGuid(),
            Name = "Test client",
            TypeName = DownloadClientTypeName.qBittorrent,
            Type = DownloadClientType.Torrent,
            Host = new Uri("http://localhost:8080"),
        });

        if (client is IFloodTagsCapable flood)
        {
            flood.UsesFloodTags.Returns(usesFloodTags);
        }

        return client;
    }

    private static ITorrentItemWrapper CreateTorrent(string category = "movies")
    {
        ITorrentItemWrapper torrent = Substitute.For<ITorrentItemWrapper>();
        torrent.DownloadId.Returns("hash1");
        torrent.Name.Returns("Test");
        torrent.Category.Returns(category);
        return torrent;
    }

    [Fact]
    public async Task CategoryMode_CallsClient_PublishesEvent_UpdatesCategory()
    {
        IPlainCategoryChange client = CreateClient<IPlainCategoryChange>();
        ITorrentItemWrapper torrent = CreateTorrent();

        bool usedTag = await _sut.ChangeCategoryAsync(client, torrent, "target", useTag: false);

        usedTag.ShouldBeFalse();
        await client.Received(1).ChangeCategoryInClientAsync(torrent, "target", false);
        await _eventPublisher.Received(1).PublishCategoryChanged("movies", "target", false);
        torrent.Received(1).Category = "target";
    }

    [Fact]
    public async Task TagRequested_ClientWithoutTagging_FallsBackToCategory()
    {
        IPlainCategoryChange client = CreateClient<IPlainCategoryChange>();
        ITorrentItemWrapper torrent = CreateTorrent();

        bool usedTag = await _sut.ChangeCategoryAsync(client, torrent, "target", useTag: true);

        usedTag.ShouldBeFalse();
        await client.Received(1).ChangeCategoryInClientAsync(torrent, "target", false);
        await _eventPublisher.Received(1).PublishCategoryChanged("movies", "target", false);
        torrent.Received(1).Category = "target";
    }

    [Fact]
    public async Task TagRequested_TaggingClient_AddsTag_KeepsCategory()
    {
        ITaggingCategoryChange client = CreateClient<ITaggingCategoryChange>();
        ITorrentItemWrapper torrent = CreateTorrent();

        bool usedTag = await _sut.ChangeCategoryAsync(client, torrent, "target", useTag: true);

        usedTag.ShouldBeTrue();
        await client.Received(1).ChangeCategoryInClientAsync(torrent, "target", true);
        await _eventPublisher.Received(1).PublishCategoryChanged("movies", "target", true);
        torrent.DidNotReceive().Category = Arg.Any<string>();
    }

    [Fact]
    public async Task TagNotRequested_TaggingClient_ChangesCategory()
    {
        ITaggingCategoryChange client = CreateClient<ITaggingCategoryChange>();
        ITorrentItemWrapper torrent = CreateTorrent();

        bool usedTag = await _sut.ChangeCategoryAsync(client, torrent, "target", useTag: false);

        usedTag.ShouldBeFalse();
        await client.Received(1).ChangeCategoryInClientAsync(torrent, "target", false);
        torrent.Received(1).Category = "target";
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FloodTagsEnabled_AlwaysAddsTag(bool useTag)
    {
        IFloodCategoryChange client = CreateClient<IFloodCategoryChange>(usesFloodTags: true);
        ITorrentItemWrapper torrent = CreateTorrent();

        bool usedTag = await _sut.ChangeCategoryAsync(client, torrent, "target", useTag);

        usedTag.ShouldBeTrue();
        await client.Received(1).ChangeCategoryInClientAsync(torrent, "target", true);
        await _eventPublisher.Received(1).PublishCategoryChanged("movies", "target", true);
        torrent.DidNotReceive().Category = Arg.Any<string>();
    }

    [Fact]
    public async Task FloodTagsDisabled_TagRequested_ChangesCategory()
    {
        IFloodCategoryChange client = CreateClient<IFloodCategoryChange>(usesFloodTags: false);
        ITorrentItemWrapper torrent = CreateTorrent();

        bool usedTag = await _sut.ChangeCategoryAsync(client, torrent, "target", useTag: true);

        usedTag.ShouldBeFalse();
        await client.Received(1).ChangeCategoryInClientAsync(torrent, "target", false);
        torrent.Received(1).Category = "target";
    }

    [Fact]
    public async Task NullCategory_PublishesEmptyCurrentCategory()
    {
        IPlainCategoryChange client = CreateClient<IPlainCategoryChange>();
        ITorrentItemWrapper torrent = CreateTorrent();
        torrent.Category.Returns((string?)null);

        await _sut.ChangeCategoryAsync(client, torrent, "target", useTag: false);

        await _eventPublisher.Received(1).PublishCategoryChanged(string.Empty, "target", false);
    }

    [Fact]
    public async Task DryRun_SkipsClientCall_ButPublishesEventAndUpdatesCategory()
    {
        IPlainCategoryChange client = CreateClient<IPlainCategoryChange>();
        ITorrentItemWrapper torrent = CreateTorrent();
        _dryRunInterceptor
            .InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .Returns(Task.CompletedTask);

        await _sut.ChangeCategoryAsync(client, torrent, "target", useTag: false);

        await client.DidNotReceiveWithAnyArgs().ChangeCategoryInClientAsync(default!, default!, default);
        await _eventPublisher.Received(1).PublishCategoryChanged("movies", "target", false);
        torrent.Received(1).Category = "target";
    }

    [Fact]
    public async Task ClientFails_PublishesNothing_AndRethrows()
    {
        IPlainCategoryChange client = CreateClient<IPlainCategoryChange>();
        ITorrentItemWrapper torrent = CreateTorrent();
        client.ChangeCategoryInClientAsync(torrent, "target", false).Returns(Task.FromException(new HttpRequestException("write failed")));

        await Should.ThrowAsync<HttpRequestException>(() => _sut.ChangeCategoryAsync(client, torrent, "target", useTag: false));

        await _eventPublisher.DidNotReceiveWithAnyArgs().PublishCategoryChanged(default!, default!, default);
        torrent.DidNotReceive().Category = Arg.Any<string>();
    }
}
