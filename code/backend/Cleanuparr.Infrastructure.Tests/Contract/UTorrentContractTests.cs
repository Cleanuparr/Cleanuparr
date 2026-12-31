using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Domain.Exceptions;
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
    public async Task GetTorrentFilesAsync_UnknownHash_HasNoFiles()
    {
        Skip.If(_fixture.UnavailableReason is not null, _fixture.UnavailableReason);

        List<UTorrentFile>? files;
        try
        {
            files = await _fixture.Client.GetTorrentFilesAsync(MissingHash);
        }
        catch (UTorrentException)
        {
            return;
        }

        (files is null || files.Count == 0).ShouldBeTrue();
    }
}
