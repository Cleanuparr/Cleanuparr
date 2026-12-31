using Cleanuparr.Domain.Entities.Deluge.Response;
using Cleanuparr.Domain.Enums;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Deluge;

public class GetSeedingDownloads_Tests : DelugeServiceDCTests
{
    public GetSeedingDownloads_Tests(DelugeServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task FiltersSeedingState()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var downloads = new List<DownloadStatus>
        {
            new DownloadStatus { Hash = "hash1", Name = "Torrent 1", State = DelugeState.Seeding, Private = false, Trackers = new List<Tracker>(), DownloadLocation = "/downloads" },
            new DownloadStatus { Hash = "hash2", Name = "Torrent 2", State = DelugeState.Downloading, Private = false, Trackers = new List<Tracker>(), DownloadLocation = "/downloads" },
            new DownloadStatus { Hash = "hash3", Name = "Torrent 3", State = DelugeState.Seeding, Private = false, Trackers = new List<Tracker>(), DownloadLocation = "/downloads" }
        };

        _fixture.ClientWrapper
            .GetStatusForAllTorrents()
            .Returns(downloads);

        // Act
        var result = await sut.GetSeedingDownloads(true);

        // Assert
        result.Count.ShouldBe(2);
        foreach (var item in result) { item.DownloadId.ShouldNotBeNull(); }
    }

    [Fact]
    public async Task ReturnsEmptyList_WhenNull()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetStatusForAllTorrents()
            .Returns((List<DownloadStatus>?)null);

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

        var downloads = new List<DownloadStatus>
        {
            new DownloadStatus { Hash = "", Name = "No Hash", State = DelugeState.Seeding, Private = false, Trackers = new List<Tracker>(), DownloadLocation = "/downloads" },
            new DownloadStatus { Hash = "hash1", Name = "Valid Hash", State = DelugeState.Seeding, Private = false, Trackers = new List<Tracker>(), DownloadLocation = "/downloads" }
        };

        _fixture.ClientWrapper
            .GetStatusForAllTorrents()
            .Returns(downloads);

        // Act
        var result = await sut.GetSeedingDownloads(true);

        // Assert
        result.ShouldHaveSingleItem();
        result[0].DownloadId.ShouldBe("hash1");
    }

    [Fact]
    public async Task IncludesPausedFinishedTorrents()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var downloads = new List<DownloadStatus>
        {
            new DownloadStatus { Hash = "hash1", Name = "Paused finished", State = DelugeState.Paused, IsFinished = true, Private = false, Trackers = new List<Tracker>(), DownloadLocation = "/downloads" }
        };

        _fixture.ClientWrapper
            .GetStatusForAllTorrents()
            .Returns(downloads);

        // Act
        var result = await sut.GetSeedingDownloads(true);

        // Assert
        result.ShouldHaveSingleItem();
        result[0].DownloadId.ShouldBe("hash1");
    }

    [Fact]
    public async Task IncludesQueuedFinishedTorrents()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var downloads = new List<DownloadStatus>
        {
            new DownloadStatus { Hash = "hash1", Name = "Queued finished", State = DelugeState.Queued, IsFinished = true, Private = false, Trackers = new List<Tracker>(), DownloadLocation = "/downloads" }
        };

        _fixture.ClientWrapper
            .GetStatusForAllTorrents()
            .Returns(downloads);

        // Act
        var result = await sut.GetSeedingDownloads(true);

        // Assert
        result.ShouldHaveSingleItem();
        result[0].DownloadId.ShouldBe("hash1");
    }

    [Fact]
    public async Task ExcludesPausedNotFinished()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var downloads = new List<DownloadStatus>
        {
            new DownloadStatus { Hash = "hash1", Name = "Paused mid-download", State = DelugeState.Paused, IsFinished = false, Private = false, Trackers = new List<Tracker>(), DownloadLocation = "/downloads" }
        };

        _fixture.ClientWrapper
            .GetStatusForAllTorrents()
            .Returns(downloads);

        // Act
        var result = await sut.GetSeedingDownloads(true);

        // Assert
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task ExcludesQueuedNotFinished()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var downloads = new List<DownloadStatus>
        {
            new DownloadStatus { Hash = "hash1", Name = "Queued mid-download", State = DelugeState.Queued, IsFinished = false, Private = false, Trackers = new List<Tracker>(), DownloadLocation = "/downloads" }
        };

        _fixture.ClientWrapper
            .GetStatusForAllTorrents()
            .Returns(downloads);

        // Act
        var result = await sut.GetSeedingDownloads(true);

        // Assert
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task IncludesSeedingRegardlessOfIsFinished()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var downloads = new List<DownloadStatus>
        {
            new DownloadStatus { Hash = "hash1", Name = "Seeding without IsFinished flag", State = DelugeState.Seeding, IsFinished = false, Private = false, Trackers = new List<Tracker>(), DownloadLocation = "/downloads" }
        };

        _fixture.ClientWrapper
            .GetStatusForAllTorrents()
            .Returns(downloads);

        // Act
        var result = await sut.GetSeedingDownloads(true);

        // Assert
        result.ShouldHaveSingleItem();
        result[0].DownloadId.ShouldBe("hash1");
    }
}
