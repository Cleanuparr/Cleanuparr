using Cleanuparr.Domain.Entities.Deluge.Response;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Contract;

public sealed class DelugeContractTests : IClassFixture<DelugeContractFixture>
{
    private static readonly string MissingHash = new('a', 40);

    private readonly DelugeContractFixture _fixture;

    public DelugeContractTests(DelugeContractFixture fixture)
    {
        _fixture = fixture;
    }

    [SkippableFact]
    public async Task GetTorrentFiles_UnknownHash_TimesOut()
    {
        Skip.If(_fixture.UnavailableReason is not null, _fixture.UnavailableReason);

        await Should.ThrowAsync<TaskCanceledException>(
            () => _fixture.Client.GetTorrentFiles(MissingHash));
    }

    [SkippableFact]
    public async Task GetTorrentStatus_UnknownHash_ReturnsNull()
    {
        Skip.If(_fixture.UnavailableReason is not null, _fixture.UnavailableReason);

        DownloadStatus? status = await _fixture.Client.GetTorrentStatus(MissingHash);

        status.ShouldBeNull();
    }
}
