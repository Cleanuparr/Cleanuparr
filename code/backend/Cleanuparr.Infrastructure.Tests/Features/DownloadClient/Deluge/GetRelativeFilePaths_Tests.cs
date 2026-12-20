using Cleanuparr.Domain.Entities.Deluge.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient.Deluge;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Deluge;

public class GetRelativeFilePaths_Tests : DelugeServiceDCTests
{
    public GetRelativeFilePaths_Tests(DelugeServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task ReturnsFilePathsFromFetchedFiles()
    {
        var sut = _fixture.CreateSut();
        var wrapper = new DelugeItemWrapper(new DownloadStatus
        {
            Hash = "hash1",
            Name = "Renamed Display",
            Trackers = new List<Tracker>(),
            DownloadLocation = "/downloads"
        });
        _fixture.ClientWrapper
            .GetTorrentFiles("hash1")
            .Returns(new DelugeContents
            {
                Contents = new Dictionary<string, DelugeFileOrDirectory>
                {
                    { "file1.mkv", new DelugeFileOrDirectory { Type = "file", Priority = 1, Index = 0, Path = "show/file1.mkv" } },
                    { "file2.mkv", new DelugeFileOrDirectory { Type = "file", Priority = 1, Index = 1, Path = "show/file2.mkv" } }
                }
            });

        IReadOnlyCollection<string> files = await sut.GetRelativeFilePathsAsync(wrapper);

        files.ShouldBe(["show/file1.mkv", "show/file2.mkv"], ignoreOrder: true);
    }

    [Fact]
    public async Task ReturnsEmpty_WhenClientReturnsNull()
    {
        var sut = _fixture.CreateSut();
        var wrapper = new DelugeItemWrapper(new DownloadStatus
        {
            Hash = "hash1",
            Name = "some-show",
            Trackers = new List<Tracker>(),
            DownloadLocation = "/downloads"
        });
        _fixture.ClientWrapper
            .GetTorrentFiles("hash1")
            .Returns((DelugeContents?)null);

        IReadOnlyCollection<string> files = await sut.GetRelativeFilePathsAsync(wrapper);

        files.ShouldBeEmpty();
    }

    [Fact]
    public async Task ReturnsEmpty_WhenDownloadIdIsMissing()
    {
        var sut = _fixture.CreateSut();
        var wrapper = new DelugeItemWrapper(new DownloadStatus
        {
            Hash = "",
            Name = "some-show",
            Trackers = new List<Tracker>(),
            DownloadLocation = "/downloads"
        });

        IReadOnlyCollection<string> files = await sut.GetRelativeFilePathsAsync(wrapper);

        files.ShouldBeEmpty();
        await _fixture.ClientWrapper.DidNotReceive().GetTorrentFiles(Arg.Any<string>());
    }
}
