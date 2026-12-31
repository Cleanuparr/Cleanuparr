using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class GetSeedingDownloads_Tests : RTorrentServiceDCTests
{
    public GetSeedingDownloads_Tests(RTorrentServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task FiltersSeedingState()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var downloads = new List<RTorrentTorrent>
        {
            new RTorrentTorrent { Hash = "HASH1", Name = "Torrent 1", State = 1, Complete = 1, IsPrivate = 0, Label = "" },
            new RTorrentTorrent { Hash = "HASH2", Name = "Torrent 2", State = 1, Complete = 0, IsPrivate = 0, Label = "" }, // Downloading, not seeding
            new RTorrentTorrent { Hash = "HASH3", Name = "Torrent 3", State = 1, Complete = 1, IsPrivate = 0, Label = "" },
            new RTorrentTorrent { Hash = "HASH4", Name = "Torrent 4", State = 0, Complete = 1, IsPrivate = 0, Label = "" }, // Stopped but finished
            new RTorrentTorrent { Hash = "HASH5", Name = "Torrent 5", State = 0, Complete = 0, IsPrivate = 0, Label = "" } // Stopped and unfinished
        };

        _fixture.ClientWrapper
            .GetAllTorrentsAsync()
            .Returns(downloads);

        _fixture.ClientWrapper
            .GetTrackersAsync("HASH1")
            .Returns(new List<string>());

        _fixture.ClientWrapper
            .GetTrackersAsync("HASH3")
            .Returns(new List<string>());

        _fixture.ClientWrapper
            .GetTrackersAsync("HASH4")
            .Returns(new List<string>());

        // Act
        var result = await sut.GetSeedingDownloads(true);

        // Assert - every finished torrent is returned, started or stopped
        result.Select(x => x.DownloadId).ShouldBe(["HASH1", "HASH3", "HASH4"]);
    }

    [Fact]
    public async Task SkipsTorrentGoneBeforeItsTrackers()
    {
        RTorrentService sut = _fixture.CreateSut();
        _fixture.ClientWrapper
            .GetAllTorrentsAsync()
            .Returns(new List<RTorrentTorrent>
            {
                new RTorrentTorrent { Hash = "GONE", Name = "Gone", State = 1, Complete = 1 },
                new RTorrentTorrent { Hash = "LIVE", Name = "Live", State = 1, Complete = 1 }
            });
        _fixture.ClientWrapper.GetTrackersAsync("GONE").Returns((List<string>?)null);
        _fixture.ClientWrapper.GetTrackersAsync("LIVE").Returns(new List<string>());

        List<ITorrentItemWrapper> result = await sut.GetSeedingDownloads(true);

        result.Select(x => x.DownloadId).ShouldBe(["LIVE"]);
    }

    [Fact]
    public async Task ReturnsEmptyList_WhenNoTorrents()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetAllTorrentsAsync()
            .Returns(new List<RTorrentTorrent>());

        // Act
        var result = await sut.GetSeedingDownloads(true);

        // Assert
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task SkipsTorrentsWithEmptyHash()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var downloads = new List<RTorrentTorrent>
        {
            new RTorrentTorrent { Hash = "", Name = "No Hash", State = 1, Complete = 1, IsPrivate = 0, Label = "" },
            new RTorrentTorrent { Hash = "HASH1", Name = "Valid Hash", State = 1, Complete = 1, IsPrivate = 0, Label = "" }
        };

        _fixture.ClientWrapper
            .GetAllTorrentsAsync()
            .Returns(downloads);

        _fixture.ClientWrapper
            .GetTrackersAsync("HASH1")
            .Returns(new List<string>());

        // Act
        var result = await sut.GetSeedingDownloads(true);

        // Assert
        result.ShouldHaveSingleItem();
        result[0].DownloadId.ShouldBe("HASH1");
    }

    [Fact]
    public async Task FetchesTrackerDataForSeedingTorrents()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var downloads = new List<RTorrentTorrent>
        {
            new RTorrentTorrent { Hash = "HASH1", Name = "Torrent 1", State = 1, Complete = 1, IsPrivate = 0, Label = "" }
        };

        var trackers = new List<string>
        {
            "http://tracker.example.com:6969/announce",
            "http://tracker.other.org:8080/announce"
        };

        _fixture.ClientWrapper
            .GetAllTorrentsAsync()
            .Returns(downloads);

        _fixture.ClientWrapper
            .GetTrackersAsync("HASH1")
            .Returns(trackers);

        // Act
        var result = await sut.GetSeedingDownloads(true);

        // Assert
        result.ShouldHaveSingleItem();
        var wrapper = result[0];
        wrapper.TrackerDomains.ShouldContain("tracker.example.com");
        wrapper.TrackerDomains.ShouldContain("tracker.other.org");

        await _fixture.ClientWrapper.Received(1)
            .GetTrackersAsync("HASH1");
    }

    [Fact]
    public async Task DoesNotRequestTrackers_WhenTrackersAreNotRequested()
    {
        RTorrentService sut = _fixture.CreateSut();

        List<RTorrentTorrent> downloads = new()
        {
            new RTorrentTorrent { Hash = "HASH1", Name = "Torrent 1", State = 1, Complete = 1, IsPrivate = 0, Label = "" }
        };

        _fixture.ClientWrapper
            .GetAllTorrentsAsync()
            .Returns(downloads);

        List<ITorrentItemWrapper> result = await sut.GetSeedingDownloads(false);

        result.ShouldHaveSingleItem().TrackerDomains.ShouldBeEmpty();
        await _fixture.ClientWrapper.DidNotReceive().GetTrackersAsync(Arg.Any<string>());
    }
}
