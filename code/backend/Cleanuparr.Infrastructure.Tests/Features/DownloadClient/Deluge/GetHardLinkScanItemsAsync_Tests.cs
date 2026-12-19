using Cleanuparr.Domain.Entities.Deluge.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.Deluge;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Deluge;

public class GetHardLinkScanItemsAsync_Tests : DelugeServiceDCTests
{
    public GetHardLinkScanItemsAsync_Tests(DelugeServiceFixture fixture) : base(fixture)
    {
    }

    private static DelugeItemWrapper CreateWrapper() =>
        new(new DownloadStatus { Hash = "hash1", Name = "Test", Label = "movies", Trackers = new List<Tracker>(), DownloadLocation = "/downloads" });

    [Fact]
    public async Task ExceptionGettingFiles_ReturnsNull()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentFiles("hash1")
            .Throws(new InvalidOperationException("Failed to get files"));

        // Act
        var result = await sut.GetHardLinkScanItemsAsync(CreateWrapper());

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task NullContents_ReturnsNoFiles()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentFiles("hash1")
            .Returns(new DelugeContents { Contents = null });

        // Act
        var result = await sut.GetHardLinkScanItemsAsync(CreateWrapper());

        // Assert
        result.ShouldNotBeNull();
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task MapsPriorityToAction_AndCombinesDownloadLocationWithFilePath()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentFiles("hash1")
            .Returns(new DelugeContents
            {
                Contents = new Dictionary<string, DelugeFileOrDirectory>
                {
                    { "file1.mkv", new DelugeFileOrDirectory { Type = "file", Priority = 0, Index = 0, Path = "file1.mkv" } },
                    { "file2.mkv", new DelugeFileOrDirectory { Type = "file", Priority = 1, Index = 1, Path = "show/file2.mkv" } }
                }
            });

        // Act
        var result = (await sut.GetHardLinkScanItemsAsync(CreateWrapper()))?.ToList();

        // Assert
        result.ShouldNotBeNull();
        result.Count.ShouldBe(2);
        result[0].Action.ShouldBe(HardLinkScanAction.SkipUnwanted);
        result[1].Action.ShouldBe(HardLinkScanAction.CheckHardLinks);
        result[1].FilePath.ShouldBe(string.Join(Path.DirectorySeparatorChar, Path.Combine("/downloads", "show/file2.mkv").Split('\\', '/')));
    }
}
