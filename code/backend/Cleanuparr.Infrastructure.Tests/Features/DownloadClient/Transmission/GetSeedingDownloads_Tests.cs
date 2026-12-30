using NSubstitute;
using Transmission.API.RPC.Entity;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Transmission;

public class GetSeedingDownloads_Tests : TransmissionServiceDCTests
{
    public GetSeedingDownloads_Tests(TransmissionServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task FiltersStatus5And6()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var torrents = new TransmissionTorrents
        {
            Torrents = new[]
            {
                new TorrentInfo { HashString = "hash1", Name = "Torrent 1", Status = 5 }, // Seeding
                new TorrentInfo { HashString = "hash2", Name = "Torrent 2", Status = 4 }, // Downloading
                new TorrentInfo { HashString = "hash3", Name = "Torrent 3", Status = 6 }  // Seeding
            }
        };

        _fixture.ClientWrapper
            .TorrentGetAsync(Arg.Any<string[]>(), Arg.Any<string?>())
            .Returns(torrents);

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
            .TorrentGetAsync(Arg.Any<string[]>(), Arg.Any<string?>())
            .Returns((TransmissionTorrents?)null);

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

        var torrents = new TransmissionTorrents
        {
            Torrents = new[]
            {
                new TorrentInfo { HashString = "", Name = "No Hash", Status = 5 },
                new TorrentInfo { HashString = "hash1", Name = "Valid Hash", Status = 5 }
            }
        };

        _fixture.ClientWrapper
            .TorrentGetAsync(Arg.Any<string[]>(), Arg.Any<string?>())
            .Returns(torrents);

        // Act
        var result = await sut.GetSeedingDownloads(true);

        // Assert
        result.ShouldHaveSingleItem();
        result[0].DownloadId.ShouldBe("hash1");
    }

    [Fact]
    public async Task ReturnsEmptyList_WhenTorrentsNull()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var torrents = new TransmissionTorrents
        {
            Torrents = null
        };

        _fixture.ClientWrapper
            .TorrentGetAsync(Arg.Any<string[]>(), Arg.Any<string?>())
            .Returns(torrents);

        // Act
        var result = await sut.GetSeedingDownloads(true);

        // Assert
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task IncludesStoppedFinishedTorrents()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var torrents = new TransmissionTorrents
        {
            Torrents = new[]
            {
                new TorrentInfo { HashString = "hash1", Name = "Stopped finished", Status = 0, IsFinished = true }
            }
        };

        _fixture.ClientWrapper
            .TorrentGetAsync(Arg.Any<string[]>(), Arg.Any<string?>())
            .Returns(torrents);

        // Act
        var result = await sut.GetSeedingDownloads(true);

        // Assert
        result.ShouldHaveSingleItem();
        result[0].DownloadId.ShouldBe("hash1");
    }

    [Fact]
    public async Task ExcludesStoppedNotFinished()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var torrents = new TransmissionTorrents
        {
            Torrents = new[]
            {
                new TorrentInfo { HashString = "hash1", Name = "Stopped mid-download", Status = 0, IsFinished = false }
            }
        };

        _fixture.ClientWrapper
            .TorrentGetAsync(Arg.Any<string[]>(), Arg.Any<string?>())
            .Returns(torrents);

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

        var torrents = new TransmissionTorrents
        {
            Torrents = new[]
            {
                new TorrentInfo { HashString = "hash1", Name = "Seeding without IsFinished flag", Status = 6, IsFinished = false }
            }
        };

        _fixture.ClientWrapper
            .TorrentGetAsync(Arg.Any<string[]>(), Arg.Any<string?>())
            .Returns(torrents);

        // Act
        var result = await sut.GetSeedingDownloads(true);

        // Assert
        result.ShouldHaveSingleItem();
        result[0].DownloadId.ShouldBe("hash1");
    }
}
