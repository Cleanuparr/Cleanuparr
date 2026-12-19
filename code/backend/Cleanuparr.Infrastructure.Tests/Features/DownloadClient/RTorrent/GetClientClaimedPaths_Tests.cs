using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class GetClientClaimedPaths_Tests : RTorrentServiceDCTests
{
    public GetClientClaimedPaths_Tests(RTorrentServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task ClaimsBasePathAndDirectory()
    {
        // rTorrent resolves base_path (content root) and directory (its parent) itself;
        // no file lookup, and the display name is never involved.
        var sut = _fixture.CreateSut();
        RTorrentItemWrapper wrapper = new(new RTorrentTorrent
        {
            Hash = "HASH1",
            Name = "Renamed Display",
            BasePath = "/downloads/show",
            Directory = "/downloads"
        }, null, TimeProvider.System, false);

        IReadOnlyList<string> claimed = await sut.GetClientClaimedPathsAsync(new Domain.Entities.ITorrentItemWrapper[] { wrapper });

        claimed.ShouldContain("/downloads/show");
        claimed.ShouldContain("/downloads");
        claimed.ShouldNotContain("/downloads/Renamed Display");
    }
}
