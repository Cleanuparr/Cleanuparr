using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.UTorrent;

public class GetSeedingDownloads_Tests : UTorrentServiceDCTests
{
    public GetSeedingDownloads_Tests(UTorrentServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task FiltersSeedingTorrents()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var torrents = new List<UTorrentItem>
        {
            new UTorrentItem { Hash = "hash1", Name = "Torrent 1", Status = 9, DateCompleted = 1000 }, // Seeding (Started + Checked, DateCompleted > 0)
            new UTorrentItem { Hash = "hash2", Name = "Torrent 2", Status = 9, DateCompleted = 0 },  // Downloading (Started + Checked, DateCompleted = 0)
            new UTorrentItem { Hash = "hash3", Name = "Torrent 3", Status = 9, DateCompleted = 2000 }  // Seeding (Started + Checked, DateCompleted > 0)
        };

        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(torrents);

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync("hash1")
            .Returns(new UTorrentProperties { Hash = "hash1", Pex = 1, Trackers = "" });

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync("hash3")
            .Returns(new UTorrentProperties { Hash = "hash3", Pex = 1, Trackers = "" });

        // Act
        var result = await sut.GetSeedingDownloads(true);

        // Assert
        result.Count.ShouldBe(2);
    }

    [Fact]
    public async Task ReturnsEmptyList_WhenNoSeedingTorrents()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var torrents = new List<UTorrentItem>
        {
            new UTorrentItem { Hash = "hash1", Name = "Torrent 1", Status = 9 } // Not seeding
        };

        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(torrents);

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

        var torrents = new List<UTorrentItem>
        {
            new UTorrentItem { Hash = "", Name = "No Hash", Status = 9, DateCompleted = 1000 },
            new UTorrentItem { Hash = "hash1", Name = "Valid Hash", Status = 9, DateCompleted = 1000 }
        };

        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(torrents);

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync("hash1")
            .Returns(new UTorrentProperties { Hash = "hash1", Pex = 1, Trackers = "" });

        // Act
        var result = await sut.GetSeedingDownloads(true);

        // Assert
        result.ShouldHaveSingleItem();
        result[0].DownloadId.ShouldBe("hash1");
    }

    [Fact]
    public async Task SkipsTorrent_WhenPropertiesAreNull()
    {
        // Arrange
        UTorrentService sut = _fixture.CreateSut();

        List<UTorrentItem> torrents =
        [
            new UTorrentItem { Hash = "hash1", Name = "Deleted Torrent", Status = 9, DateCompleted = 1000 },
            new UTorrentItem { Hash = "hash2", Name = "Live Torrent", Status = 9, DateCompleted = 2000 }
        ];

        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(torrents);

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync("hash1")
            .Returns((UTorrentProperties?)null);

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync("hash2")
            .Returns(new UTorrentProperties { Hash = "hash2", Pex = 1, Trackers = "" });

        // Act
        List<ITorrentItemWrapper> result = await sut.GetSeedingDownloads(true);

        // Assert
        result.ShouldHaveSingleItem();
        result[0].DownloadId.ShouldBe("hash2");
    }

    [Fact]
    public async Task IncludesStoppedFinishedTorrent()
    {
        // Arrange
        UTorrentService sut = _fixture.CreateSut();

        List<UTorrentItem> torrents =
        [
            new UTorrentItem
            {
                Hash = "hash1",
                Name = "Stopped",
                Status = UTorrentStatus.Checked | UTorrentStatus.Loaded,
                DateCompleted = 1000
            }
        ];

        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(torrents);

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync("hash1")
            .Returns(new UTorrentProperties { Hash = "hash1", Pex = 1, Trackers = "" });

        // Act
        List<ITorrentItemWrapper> result = await sut.GetSeedingDownloads(true);

        // Assert
        result.ShouldHaveSingleItem();
        result[0].DownloadId.ShouldBe("hash1");
    }

    [Fact]
    public async Task ExcludesStoppedIncompleteAndErroredTorrents()
    {
        // Arrange
        UTorrentService sut = _fixture.CreateSut();

        List<UTorrentItem> torrents =
        [
            new UTorrentItem
            {
                Hash = "hash1",
                Name = "Stopped incomplete",
                Status = UTorrentStatus.Checked | UTorrentStatus.Loaded,
                DateCompleted = 0
            },
            new UTorrentItem
            {
                Hash = "hash2",
                Name = "Stopped errored",
                Status = UTorrentStatus.Checked | UTorrentStatus.Loaded | UTorrentStatus.Error,
                DateCompleted = 1000
            }
        ];

        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(torrents);

        // Act
        List<ITorrentItemWrapper> result = await sut.GetSeedingDownloads(true);

        // Assert
        result.ShouldBeEmpty();
    }
}
