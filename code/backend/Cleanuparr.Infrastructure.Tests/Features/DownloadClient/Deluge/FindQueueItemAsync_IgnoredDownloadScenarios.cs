using Cleanuparr.Domain.Entities.Deluge.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Deluge;

public class FindQueueItemAsync_IgnoredDownloadScenarios : DelugeServiceTests
{
    public FindQueueItemAsync_IgnoredDownloadScenarios(DelugeServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task TorrentIgnoredByHash_ReturnsEmptyResult()
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        var downloadStatus = new DownloadStatus
        {
            Hash = hash,
            Name = "Test Torrent",
            State = DelugeState.Downloading,
            Private = false,
            DownloadSpeed = 1000,
            Trackers = new List<Tracker>(),
            DownloadLocation = "/downloads"
        };

        _fixture.ClientWrapper
            .GetTorrentStatus(hash)
            .Returns(downloadStatus);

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

        var downloadStatus = new DownloadStatus
        {
            Hash = hash,
            Name = "Test Torrent",
            State = DelugeState.Downloading,
            Private = false,
            DownloadSpeed = 1000,
            Label = category,
            Trackers = new List<Tracker>(),
            DownloadLocation = "/downloads"
        };

        _fixture.ClientWrapper
            .GetTorrentStatus(hash)
            .Returns(downloadStatus);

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

        var downloadStatus = new DownloadStatus
        {
            Hash = hash,
            Name = "Test Torrent",
            State = DelugeState.Downloading,
            Private = false,
            DownloadSpeed = 1000,
            Trackers = new List<Tracker>
            {
                new Tracker { Url = $"https://{trackerDomain}/announce" }
            },
            DownloadLocation = "/downloads"
        };

        _fixture.ClientWrapper
            .GetTorrentStatus(hash)
            .Returns(downloadStatus);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, new[] { trackerDomain });
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeTrue();
        result.IsIgnored.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
    }
}
