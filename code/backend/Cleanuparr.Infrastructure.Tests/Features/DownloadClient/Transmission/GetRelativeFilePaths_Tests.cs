using Cleanuparr.Infrastructure.Features.DownloadClient.Transmission;
using Transmission.API.RPC.Entity;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Transmission;

public class GetRelativeFilePaths_Tests : TransmissionServiceDCTests
{
    public GetRelativeFilePaths_Tests(TransmissionServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task ReturnsFileNamesFromTheListResponse()
    {
        // Transmission carries the files in the list response, so no extra call is made.
        var sut = _fixture.CreateSut();
        var wrapper = new TransmissionItemWrapper(new TorrentInfo
        {
            HashString = "hash1",
            Name = "Renamed Display",
            DownloadDir = "/downloads",
            Files = new[]
            {
                new TransmissionTorrentFiles { Name = "show/file1.mkv" },
                new TransmissionTorrentFiles { Name = "show/file2.mkv" }
            }
        });

        IReadOnlyCollection<string> files = await sut.GetRelativeFilePathsAsync(wrapper);

        files.ShouldBe(["show/file1.mkv", "show/file2.mkv"]);
    }

    [Fact]
    public async Task ReturnsEmpty_WhenTorrentHasNoFiles()
    {
        var sut = _fixture.CreateSut();
        var wrapper = new TransmissionItemWrapper(new TorrentInfo
        {
            HashString = "hash1",
            Name = "some-show",
            DownloadDir = "/downloads",
            Files = []
        });

        IReadOnlyCollection<string> files = await sut.GetRelativeFilePathsAsync(wrapper);

        files.ShouldBeEmpty();
    }
}
