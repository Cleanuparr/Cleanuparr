using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.UTorrent;

public class FindQueueItemAsync_IgnoredDownloadScenarios : UTorrentServiceTests
{
    public FindQueueItemAsync_IgnoredDownloadScenarios(UTorrentServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task TorrentIgnoredByHash_ReturnsEmptyResult()
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        var torrentItem = new UTorrentItem
        {
            Hash = hash,
            Name = "Test Torrent",
            Status = 9,
            DownloadSpeed = 1000
        };

        var torrentProperties = new UTorrentProperties
        {
            Hash = hash,
            Pex = 1,
            Trackers = ""
        };

        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(new List<UTorrentItem> { torrentItem });

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(hash)
            .Returns(torrentProperties);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, new[] { hash });
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeTrue();
        result.IsIgnored.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
    }

    [Fact]
    public async Task TorrentIgnoredByCategory_ReturnsEmptyResult()
    {
        const string hash = "test-hash";
        const string category = "test-category";
        var sut = _fixture.CreateSut();

        var torrentItem = new UTorrentItem
        {
            Hash = hash,
            Name = "Test Torrent",
            Status = 9,
            DownloadSpeed = 1000,
            Label = category
        };

        var torrentProperties = new UTorrentProperties
        {
            Hash = hash,
            Pex = 1,
            Trackers = ""
        };

        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(new List<UTorrentItem> { torrentItem });

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(hash)
            .Returns(torrentProperties);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, new[] { category });
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeTrue();
        result.IsIgnored.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
    }

    [Fact]
    public async Task TorrentIgnoredByTrackerDomain_ReturnsEmptyResult()
    {
        const string hash = "test-hash";
        const string trackerDomain = "tracker.example.com";
        var sut = _fixture.CreateSut();

        var torrentItem = new UTorrentItem
        {
            Hash = hash,
            Name = "Test Torrent",
            Status = 9,
            DownloadSpeed = 1000
        };

        var torrentProperties = new UTorrentProperties
        {
            Hash = hash,
            Pex = 1,
            Trackers = $"https://{trackerDomain}/announce\r\n"
        };

        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(new List<UTorrentItem> { torrentItem });

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(hash)
            .Returns(torrentProperties);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, new[] { trackerDomain });
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeTrue();
        result.IsIgnored.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
    }
}
