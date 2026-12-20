using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.UTorrent;

public class GetRelativeFilePaths_Tests : UTorrentServiceDCTests
{
    public GetRelativeFilePaths_Tests(UTorrentServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task ReturnsFileNamesFromFetchedFiles()
    {
        var sut = _fixture.CreateSut();
        var wrapper = new UTorrentItemWrapper(
            new UTorrentItem { Hash = "hash1", Name = "Renamed Display", SavePath = "/downloads" },
            new UTorrentProperties { Hash = "hash1", Pex = 1, Trackers = "" }, TimeProvider.System);
        _fixture.ClientWrapper
            .GetTorrentFilesAsync("hash1")
            .Returns(new List<UTorrentFile>
            {
                new UTorrentFile { Name = "show/file1.mkv", Priority = 1, Index = 0, Size = 1000, Downloaded = 1000 },
                new UTorrentFile { Name = "show/file2.mkv", Priority = 1, Index = 1, Size = 1000, Downloaded = 1000 }
            });

        IReadOnlyCollection<string> files = await sut.GetRelativeFilePathsAsync(wrapper);

        files.ShouldBe(["show/file1.mkv", "show/file2.mkv"]);
    }

    [Fact]
    public async Task ReturnsEmpty_WhenClientReturnsNull()
    {
        var sut = _fixture.CreateSut();
        var wrapper = new UTorrentItemWrapper(
            new UTorrentItem { Hash = "hash1", Name = "some-show", SavePath = "/downloads" },
            new UTorrentProperties { Hash = "hash1", Pex = 1, Trackers = "" }, TimeProvider.System);
        _fixture.ClientWrapper
            .GetTorrentFilesAsync("hash1")
            .Returns((List<UTorrentFile>?)null);

        IReadOnlyCollection<string> files = await sut.GetRelativeFilePathsAsync(wrapper);

        files.ShouldBeEmpty();
    }

    [Fact]
    public async Task ReturnsEmpty_WhenDownloadIdIsMissing()
    {
        var sut = _fixture.CreateSut();
        var wrapper = new UTorrentItemWrapper(
            new UTorrentItem { Hash = "", Name = "some-show", SavePath = "/downloads" },
            new UTorrentProperties { Hash = "", Pex = 1, Trackers = "" }, TimeProvider.System);

        IReadOnlyCollection<string> files = await sut.GetRelativeFilePathsAsync(wrapper);

        files.ShouldBeEmpty();
        await _fixture.ClientWrapper.DidNotReceive().GetTorrentFilesAsync(Arg.Any<string>());
    }
}
