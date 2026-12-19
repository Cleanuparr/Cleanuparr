using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.Transmission;
using Transmission.API.RPC.Entity;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Transmission;

public class GetHardLinkScanItemsAsync_Tests : TransmissionServiceDCTests
{
    public GetHardLinkScanItemsAsync_Tests(TransmissionServiceFixture fixture) : base(fixture)
    {
    }

    private static TransmissionItemWrapper CreateWrapper(
        string? downloadDir = "downloads",
        TransmissionTorrentFiles[]? files = null,
        TransmissionTorrentFileStats[]? fileStats = null) =>
        new(new TorrentInfo
        {
            Id = 123,
            HashString = "hash1",
            Name = "Test",
            DownloadDir = downloadDir,
            Files = files,
            FileStats = fileStats
        });

    [Fact]
    public async Task MissingDownloadDir_ReturnsNull()
    {
        // Arrange
        var sut = _fixture.CreateSut();
        TransmissionItemWrapper torrent = CreateWrapper(
            downloadDir: "",
            files: [new TransmissionTorrentFiles { Name = "file1.mkv" }],
            fileStats: [new TransmissionTorrentFileStats { Wanted = true }]);

        // Act
        var result = await sut.GetHardLinkScanItemsAsync(torrent);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task MissingFiles_ReturnsNull()
    {
        // Arrange
        var sut = _fixture.CreateSut();
        TransmissionItemWrapper torrent = CreateWrapper(fileStats: [new TransmissionTorrentFileStats { Wanted = true }]);

        // Act
        var result = await sut.GetHardLinkScanItemsAsync(torrent);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task MissingFileStats_ReturnsNull()
    {
        // Arrange
        var sut = _fixture.CreateSut();
        TransmissionItemWrapper torrent = CreateWrapper(files: [new TransmissionTorrentFiles { Name = "file1.mkv" }]);

        // Act
        var result = await sut.GetHardLinkScanItemsAsync(torrent);

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task UnwantedFiles_AreLeftOut_AndWantedFilesCombineDownloadDirWithName()
    {
        // Arrange
        var sut = _fixture.CreateSut();
        TransmissionItemWrapper torrent = CreateWrapper(
            files:
            [
                new TransmissionTorrentFiles { Name = "file1.mkv" },
                new TransmissionTorrentFiles { Name = "file2.mkv" },
                new TransmissionTorrentFiles { Name = "file3.mkv" }
            ],
            fileStats:
            [
                new TransmissionTorrentFileStats { Wanted = false },
                new TransmissionTorrentFileStats { Wanted = true },
                new TransmissionTorrentFileStats { Wanted = null }
            ]);

        // Act
        var result = (await sut.GetHardLinkScanItemsAsync(torrent))?.ToList();

        // Assert
        result.ShouldNotBeNull();
        result.ShouldHaveSingleItem();
        result[0].Action.ShouldBe(HardLinkScanAction.CheckHardLinks);
        result[0].FilePath.ShouldBe(string.Join(Path.DirectorySeparatorChar, Path.Combine("downloads", "file2.mkv").Split('\\', '/')));
    }
}
