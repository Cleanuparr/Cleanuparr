using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Deluge;

public class DelugeServiceDCTests : IClassFixture<DelugeServiceFixture>
{
    protected readonly DelugeServiceFixture _fixture;

    public DelugeServiceDCTests(DelugeServiceFixture fixture)
    {
        _fixture = fixture;
        _fixture.ResetMocks();
    }
}
