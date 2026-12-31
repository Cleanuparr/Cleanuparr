using Cleanuparr.Domain.Entities.RTorrent.Response;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Contract;

public sealed class RTorrentContractTests : IClassFixture<RTorrentContractFixture>
{
    private static readonly string MissingHash = new('A', 40);

    private readonly RTorrentContractFixture _fixture;

    public RTorrentContractTests(RTorrentContractFixture fixture)
    {
        _fixture = fixture;
    }

    [SkippableFact]
    public async Task GetTorrentFilesAsync_UnknownHash_ReturnsNull()
    {
        Skip.If(_fixture.UnavailableReason is not null, _fixture.UnavailableReason);

        List<RTorrentFile>? files = await _fixture.Client.GetTorrentFilesAsync(MissingHash);

        files.ShouldBeNull();
    }

    [SkippableFact]
    public async Task GetTrackersAsync_UnknownHash_ReturnsNull()
    {
        Skip.If(_fixture.UnavailableReason is not null, _fixture.UnavailableReason);

        List<string>? trackers = await _fixture.Client.GetTrackersAsync(MissingHash);

        trackers.ShouldBeNull();
    }
}
