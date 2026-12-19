using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using NSubstitute;
using QBittorrent.Client;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.QBittorrent;

public class GetRelativeFilePaths_Tests : QBitServiceDCTests
{
    public GetRelativeFilePaths_Tests(QBitServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task ReturnsFileNamesFromTheFileList()
    {
        var sut = _fixture.CreateSut();
        var wrapper = new QBitItemWrapper(
            new TorrentInfo { Hash = "hash1", Name = "Renamed Display Name", SavePath = "/downloads" },
            Array.Empty<TorrentTracker>(),
            false);
        _fixture.ClientWrapper
            .GetTorrentContentsAsync("hash1")
            .Returns(new[]
            {
                new TorrentContent { Index = 0, Name = "actual-folder/file1.bin", Priority = TorrentContentPriority.Normal },
                new TorrentContent { Index = 1, Name = "actual-folder/file2.bin", Priority = TorrentContentPriority.Normal }
            });

        IReadOnlyCollection<string> files = await sut.GetRelativeFilePathsAsync(wrapper);

        files.ShouldBe(["actual-folder/file1.bin", "actual-folder/file2.bin"]);
    }

    [Fact]
    public async Task ReturnsEmpty_WhenFileListUnavailable()
    {
        var sut = _fixture.CreateSut();
        var wrapper = new QBitItemWrapper(
            new TorrentInfo { Hash = "hash1", Name = "some-show", SavePath = "/downloads" },
            Array.Empty<TorrentTracker>(),
            false);
        _fixture.ClientWrapper
            .GetTorrentContentsAsync("hash1")
            .Returns(Array.Empty<TorrentContent>());

        IReadOnlyCollection<string> files = await sut.GetRelativeFilePathsAsync(wrapper);

        files.ShouldBeEmpty();
    }

    [Fact]
    public async Task ReturnsEmpty_WhenClientReturnsNull()
    {
        var sut = _fixture.CreateSut();
        var wrapper = new QBitItemWrapper(
            new TorrentInfo { Hash = "hash1", Name = "some-show", SavePath = "/downloads" },
            Array.Empty<TorrentTracker>(),
            false);
        _fixture.ClientWrapper
            .GetTorrentContentsAsync("hash1")
            .Returns((IReadOnlyList<TorrentContent>?)null);

        IReadOnlyCollection<string> files = await sut.GetRelativeFilePathsAsync(wrapper);

        files.ShouldBeEmpty();
    }

    [Fact]
    public async Task ReturnsEmpty_WhenDownloadIdIsMissing()
    {
        var sut = _fixture.CreateSut();
        var wrapper = new QBitItemWrapper(
            new TorrentInfo { Hash = "", Name = "some-show", SavePath = "/downloads" },
            Array.Empty<TorrentTracker>(),
            false);

        IReadOnlyCollection<string> files = await sut.GetRelativeFilePathsAsync(wrapper);

        files.ShouldBeEmpty();
        await _fixture.ClientWrapper.DidNotReceive().GetTorrentContentsAsync(Arg.Any<string>());
    }
}
