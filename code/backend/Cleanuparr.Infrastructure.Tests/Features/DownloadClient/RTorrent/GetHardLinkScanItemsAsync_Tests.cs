using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class GetHardLinkScanItemsAsync_Tests : RTorrentServiceDCTests
{
    public GetHardLinkScanItemsAsync_Tests(RTorrentServiceFixture fixture) : base(fixture)
    {
    }

    private static RTorrentItemWrapper CreateWrapper(string? directory, string? basePath) =>
        new(new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "movies", Directory = directory, BasePath = basePath },
            null, TimeProvider.System, false);

    private static string Normalize(string directory, string file) =>
        string.Join(Path.DirectorySeparatorChar, Path.Combine(directory, file).Split('\\', '/'));

    [Fact]
    public async Task TorrentGoneBeforeItsFiles_ReturnsNull()
    {
        RTorrentService sut = _fixture.CreateSut();
        _fixture.ClientWrapper.GetTorrentFilesAsync("HASH1").Returns((List<RTorrentFile>?)null);

        IEnumerable<(string FilePath, HardLinkScanAction Action)>? result = await sut.GetHardLinkScanItemsAsync(CreateWrapper(null, "/downloads"));

        result.ShouldBeNull();
    }

    [Fact]
    public async Task GetFilesThrows_ReturnsNull()
    {
        // Arrange
        RTorrentService sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentFilesAsync("HASH1")
            .Throws(new InvalidOperationException("Failed to get files"));

        // Act
        var result = await sut.GetHardLinkScanItemsAsync(CreateWrapper(null, "/downloads"));

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public async Task MapsPriorityToAction()
    {
        // Arrange
        RTorrentService sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentFilesAsync("HASH1")
            .Returns(new List<RTorrentFile>
            {
                new RTorrentFile { Index = 0, Path = "file1.mkv", Priority = 0 },
                new RTorrentFile { Index = 1, Path = "file2.mkv", Priority = 1 }
            });

        // Act
        var result = (await sut.GetHardLinkScanItemsAsync(CreateWrapper(null, "/downloads")))?.ToList();

        // Assert
        result.ShouldNotBeNull();
        result.Count.ShouldBe(2);
        result[0].Action.ShouldBe(HardLinkScanAction.SkipUnwanted);
        result[1].Action.ShouldBe(HardLinkScanAction.CheckHardLinks);
    }

    [Fact]
    public async Task UsesDirectoryOverBasePathForFilePath()
    {
        // Arrange
        RTorrentService sut = _fixture.CreateSut();

        // Single-file torrent: BasePath is the full file path, Directory is the containing dir
        _fixture.ClientWrapper
            .GetTorrentFilesAsync("HASH1")
            .Returns(new List<RTorrentFile> { new RTorrentFile { Index = 0, Path = "movie.mkv", Priority = 1 } });

        // Act
        var result = (await sut.GetHardLinkScanItemsAsync(CreateWrapper("/downloads", "/downloads/movie.mkv")))?.ToList();

        // Assert
        result.ShouldNotBeNull();
        result.ShouldHaveSingleItem();
        result[0].FilePath.ShouldBe(Normalize("/downloads", "movie.mkv"));
    }

    [Fact]
    public async Task FallsBackToBasePathWhenDirectoryNull()
    {
        // Arrange
        RTorrentService sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentFilesAsync("HASH1")
            .Returns(new List<RTorrentFile> { new RTorrentFile { Index = 0, Path = "file1.mkv", Priority = 1 } });

        // Act
        var result = (await sut.GetHardLinkScanItemsAsync(CreateWrapper(null, "/downloads")))?.ToList();

        // Assert
        result.ShouldNotBeNull();
        result.ShouldHaveSingleItem();
        result[0].FilePath.ShouldBe(Normalize("/downloads", "file1.mkv"));
    }
}
