using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.UTorrent;

public class GetHardLinkScanItemsAsync_Tests : UTorrentServiceDCTests
{
    public GetHardLinkScanItemsAsync_Tests(UTorrentServiceFixture fixture) : base(fixture)
    {
    }

    private static UTorrentItemWrapper CreateWrapper() =>
        new(new UTorrentItem { Hash = "hash1", Name = "Test", Label = "movies", SavePath = "/downloads" },
            new UTorrentProperties { Hash = "hash1", Pex = 1, Trackers = "" }, TimeProvider.System);

    [Fact]
    public async Task NullFilesResponse_ReturnsNull()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentFilesAsync("hash1")
            .Returns((List<UTorrentFile>?)null);

        // Act
        var result = await sut.GetHardLinkScanItemsAsync(CreateWrapper());

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task EmptyFilesResponse_ReturnsNoFiles()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentFilesAsync("hash1")
            .Returns(new List<UTorrentFile>());

        // Act
        var result = await sut.GetHardLinkScanItemsAsync(CreateWrapper());

        // Assert
        result.ShouldNotBeNull();
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task MapsPriorityToAction_AndCombinesSavePathWithFileName()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentFilesAsync("hash1")
            .Returns(new List<UTorrentFile>
            {
                new UTorrentFile { Name = "file1.mkv", Priority = 0 },
                new UTorrentFile { Name = "file2.mkv", Priority = 1 }
            });

        // Act
        var result = (await sut.GetHardLinkScanItemsAsync(CreateWrapper()))?.ToList();

        // Assert
        result.ShouldNotBeNull();
        result.Count.ShouldBe(2);
        result[0].Action.ShouldBe(HardLinkScanAction.SkipUnwanted);
        result[1].Action.ShouldBe(HardLinkScanAction.CheckHardLinks);
        result[1].FilePath.ShouldBe(string.Join(Path.DirectorySeparatorChar, Path.Combine("/downloads", "file2.mkv").Split('\\', '/')));
    }
}
