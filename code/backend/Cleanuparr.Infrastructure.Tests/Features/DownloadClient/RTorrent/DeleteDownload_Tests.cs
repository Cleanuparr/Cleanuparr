using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Cleanuparr.Persistence.Models.Configuration;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

[Collection("ConfigPathState")]
public class DeleteDownload_Tests : RTorrentServiceDCTests
{
    public DeleteDownload_Tests(RTorrentServiceFixture fixture) : base(fixture)
    {
    }


    [Fact]
    public async Task NormalizesHashToUppercase()
    {
        // Arrange
        var sut = _fixture.CreateSut();
        var hash = "lowercase";
        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns(hash);
        mockTorrent.SavePath.Returns("/test/path");

        _fixture.ClientWrapper
            .DeleteTorrentAsync("LOWERCASE")
            .Returns(Task.CompletedTask);

        // Act
        await sut.DeleteDownload(mockTorrent, deleteSourceFiles: false);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .DeleteTorrentAsync("LOWERCASE");
    }

    [Fact]
    public async Task RemapsSavePathBeforeDeletingFiles()
    {
        // Arrange
        string targetRoot = Directory.CreateTempSubdirectory().FullName;
        string targetPath = Path.Combine(targetRoot, "seed-rule-tracker");
        Directory.CreateDirectory(targetPath);
        File.WriteAllText(Path.Combine(targetPath, "file.txt"), "content");

        DownloadClientConfig config = new()
        {
            Id = Guid.NewGuid(),
            Name = "Test rTorrent Client",
            TypeName = Domain.Enums.DownloadClientTypeName.rTorrent,
            Type = Domain.Enums.DownloadClientType.Torrent,
            Enabled = true,
            Host = new Uri("http://localhost/RPC2"),
            Username = "admin",
            Password = "admin",
            UrlBase = "",
            DownloadDirectorySource = "/downloads",
            DownloadDirectoryTarget = targetRoot,
        };
        var sut = _fixture.CreateSut(config);

        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("hash");
        mockTorrent.SavePath.Returns("/downloads/seed-rule-tracker");

        try
        {
            // Act
            await sut.DeleteDownload(mockTorrent, deleteSourceFiles: true);

            // Assert
            Directory.Exists(targetPath).ShouldBeFalse();
        }
        finally
        {
            if (Directory.Exists(targetRoot))
            {
                Directory.Delete(targetRoot, true);
            }
        }
    }

    [Fact]
    public async Task Throws_WhenSavePathIsEmpty()
    {
        // Arrange
        RTorrentService sut = _fixture.CreateSut();
        ITorrentItemWrapper mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("hash");
        mockTorrent.SavePath.Returns(string.Empty);

        // Act & Assert
        await Should.ThrowAsync<IOException>(() => sut.DeleteDownload(mockTorrent, deleteSourceFiles: true));
        await _fixture.ClientWrapper.DidNotReceive().StopTorrentAsync(Arg.Any<string>());
        await _fixture.ClientWrapper.DidNotReceive().DeleteTorrentAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task DeletesOnlyTheFile_WhenClosedSingleFileTorrentHasNoBasePath()
    {
        // Arrange
        string root = Directory.CreateTempSubdirectory().FullName;
        string filePath = Path.Combine(root, "movie.mkv");
        string siblingPath = Path.Combine(root, "other.mkv");
        File.WriteAllText(filePath, "content");
        File.WriteAllText(siblingPath, "content");

        RTorrentService sut = _fixture.CreateSut();
        RTorrentTorrent torrent = new()
        {
            Hash = "HASH1",
            Name = "movie.mkv",
            BasePath = "",
            Directory = root,
            IsMultiFile = 0,
        };
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        try
        {
            // Act
            await sut.DeleteDownload(wrapper, deleteSourceFiles: true);

            // Assert
            File.Exists(filePath).ShouldBeFalse();
            File.Exists(siblingPath).ShouldBeTrue();
            await _fixture.ClientWrapper.Received(1).DeleteTorrentAsync("HASH1");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }
}
