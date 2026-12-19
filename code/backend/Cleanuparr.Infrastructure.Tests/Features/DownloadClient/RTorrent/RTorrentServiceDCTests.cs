using Cleanuparr.Persistence.Models.Configuration;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class RTorrentServiceDCTests : IClassFixture<RTorrentServiceFixture>
{
    protected readonly RTorrentServiceFixture _fixture;

    public RTorrentServiceDCTests(RTorrentServiceFixture fixture)
    {
        _fixture = fixture;
        _fixture.ResetMocks();
    }

    protected static DownloadClientConfig CreateFloodConfig() => new()
    {
        Id = Guid.NewGuid(),
        Name = "Test rTorrent Client",
        TypeName = Domain.Enums.DownloadClientTypeName.rTorrent,
        Type = Domain.Enums.DownloadClientType.Torrent,
        Enabled = true,
        Host = new Uri("http://localhost/RPC2"),
        UrlBase = "",
        UseFloodTags = true
    };
}
