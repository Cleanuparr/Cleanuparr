using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.UTorrent;

public class UTorrentServiceTests : IClassFixture<UTorrentServiceFixture>
{
    protected readonly UTorrentServiceFixture _fixture;

    public UTorrentServiceTests(UTorrentServiceFixture fixture)
    {
        _fixture = fixture;
        _fixture.ResetMocks();
    }
}
