using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using NSubstitute;
using QBittorrent.Client;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.QBittorrent;

public class GetHardLinkScanItemsAsync_Tests : QBitServiceDCTests
{
    public GetHardLinkScanItemsAsync_Tests(QBitServiceFixture fixture) : base(fixture)
    {
    }

    private static QBitItemWrapper CreateWrapper() =>
        new(new TorrentInfo { Hash = "hash1", Name = "Test", Category = "movies", SavePath = "/downloads" }, Array.Empty<TorrentTracker>(), false);

    [Fact]
    public async Task NoFiles_ReturnsNull()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentContentsAsync("hash1")
            .Returns((IReadOnlyList<TorrentContent>?)null);

        // Act
        var result = await sut.GetHardLinkScanItemsAsync(CreateWrapper());

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task MapsPriorityToAction_AndCombinesSavePathWithFileName()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentContentsAsync("hash1")
            .Returns(new[]
            {
                new TorrentContent { Index = 0, Name = "file1.mkv", Priority = TorrentContentPriority.Skip },
                new TorrentContent { Index = 1, Name = "file2.mkv", Priority = TorrentContentPriority.Normal }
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

    [Fact]
    public async Task FileWithNullIndex_TreatsTorrentAsLinked()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentContentsAsync("hash1")
            .Returns(new[]
            {
                new TorrentContent { Index = null, Name = "file1.mkv", Priority = TorrentContentPriority.Normal },
                new TorrentContent { Index = 1, Name = "file2.mkv", Priority = TorrentContentPriority.Normal }
            });

        // Act
        var result = (await sut.GetHardLinkScanItemsAsync(CreateWrapper()))?.ToList();

        // Assert
        result.ShouldNotBeNull();
        result.ShouldHaveSingleItem();
        result[0].Action.ShouldBe(HardLinkScanAction.TreatAsLinked);
    }
}
