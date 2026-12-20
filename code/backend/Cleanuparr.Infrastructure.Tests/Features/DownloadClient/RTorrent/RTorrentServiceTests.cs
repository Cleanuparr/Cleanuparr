using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class RTorrentServiceTests : IClassFixture<RTorrentServiceFixture>
{
    protected readonly RTorrentServiceFixture _fixture;

    public RTorrentServiceTests(RTorrentServiceFixture fixture)
    {
        _fixture = fixture;
        _fixture.ResetMocks();
    }
}
