using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.UTorrent;

public class UTorrentServiceDCTests : IClassFixture<UTorrentServiceFixture>
{
    protected readonly UTorrentServiceFixture _fixture;

    public UTorrentServiceDCTests(UTorrentServiceFixture fixture)
    {
        _fixture = fixture;
        _fixture.ResetMocks();
    }
}
