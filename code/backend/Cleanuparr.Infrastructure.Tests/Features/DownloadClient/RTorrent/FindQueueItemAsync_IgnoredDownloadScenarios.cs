using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Cleanuparr.Persistence.Models.Configuration;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class FindQueueItemAsync_IgnoredDownloadScenarios : RTorrentServiceTests
{
    public FindQueueItemAsync_IgnoredDownloadScenarios(RTorrentServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task TorrentIgnoredByHash_ReturnsIgnoredResult()
    {
        const string hash = "TEST-HASH";
        RTorrentService sut = _fixture.CreateSut();
        ArrangeTorrent(new RTorrentTorrent { Hash = hash, Name = "Test Torrent", Label = "other-category" });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, new[] { hash });

        AssertIgnored(lookup);
    }

    [Fact]
    public async Task TorrentIgnoredByCategory_ReturnsIgnoredResult()
    {
        const string hash = "TEST-HASH";
        const string category = "ignored-category";
        RTorrentService sut = _fixture.CreateSut();
        ArrangeTorrent(new RTorrentTorrent { Hash = hash, Name = "Test Torrent", Label = category });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, new[] { category });

        AssertIgnored(lookup);
    }

    [Fact]
    public async Task TorrentIgnoredByFloodTag_ReturnsIgnoredResult()
    {
        const string hash = "TEST-HASH";
        const string tag = "ignored-tag";
        RTorrentService sut = _fixture.CreateSut(new DownloadClientConfig
        {
            Id = Guid.NewGuid(),
            Name = "Test rTorrent Client",
            TypeName = DownloadClientTypeName.rTorrent,
            Type = DownloadClientType.Torrent,
            Enabled = true,
            Host = new Uri("http://localhost/RPC2"),
            UrlBase = "",
            UseFloodTags = true,
        });
        ArrangeTorrent(new RTorrentTorrent { Hash = hash, Name = "Test Torrent", Label = $"movies,{tag}" });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, new[] { tag });

        AssertIgnored(lookup);
    }

    [Fact]
    public async Task TorrentIgnoredByTrackerDomain_ReturnsIgnoredResult()
    {
        const string hash = "TEST-HASH";
        const string trackerDomain = "tracker.example.com";
        RTorrentService sut = _fixture.CreateSut();
        ArrangeTorrent(
            new RTorrentTorrent { Hash = hash, Name = "Test Torrent", Label = "other-category" },
            [$"https://{trackerDomain}/announce"]);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, new[] { trackerDomain });

        AssertIgnored(lookup);
    }

    private void ArrangeTorrent(RTorrentTorrent torrent, IReadOnlyList<string>? trackers = null)
    {
        _fixture.ClientWrapper.GetTorrentAsync(torrent.Hash).Returns(torrent);
        _fixture.ClientWrapper.GetTrackersAsync(torrent.Hash).Returns(trackers?.ToList() ?? []);
    }

    private static void AssertIgnored(QueueItemLookup lookup)
    {
        lookup.ShouldBeOfType<DecidedLookup>();
        lookup.Result.Found.ShouldBeTrue();
        lookup.Result.IsIgnored.ShouldBeTrue();
        lookup.Result.ShouldRemove.ShouldBeFalse();
    }
}
