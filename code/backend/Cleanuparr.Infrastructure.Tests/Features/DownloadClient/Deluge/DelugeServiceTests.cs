using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Deluge;

public class DelugeServiceTests : IClassFixture<DelugeServiceFixture>
{
    protected readonly DelugeServiceFixture _fixture;

    public DelugeServiceTests(DelugeServiceFixture fixture)
    {
        _fixture = fixture;
        _fixture.ResetMocks();
    }
}
