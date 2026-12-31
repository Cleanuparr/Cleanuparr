using Cleanuparr.Domain.Entities.UTorrent.Response;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Contract;

public sealed class UTorrentContractTests : IClassFixture<UTorrentContractFixture>
{
    private static readonly string MissingHash = new('a', 40);

    private readonly UTorrentContractFixture _fixture;

    public UTorrentContractTests(UTorrentContractFixture fixture)
    {
        _fixture = fixture;
    }

    [SkippableFact]
    public async Task GetTorrentFilesAsync_UnknownHash_ReturnsNull()
    {
        Skip.If(_fixture.UnavailableReason is not null, _fixture.UnavailableReason);

        List<UTorrentFile>? files = await _fixture.Client.GetTorrentFilesAsync(MissingHash);

        files.ShouldBeNull();
    }

    [SkippableFact]
    public async Task GetTorrentPropertiesAsync_UnknownHash_ReturnsNull()
    {
        Skip.If(_fixture.UnavailableReason is not null, _fixture.UnavailableReason);

        UTorrentProperties? properties = await _fixture.Client.GetTorrentPropertiesAsync(MissingHash);

        properties.ShouldBeNull();
    }
}
