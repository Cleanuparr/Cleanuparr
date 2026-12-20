using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Sabnzbd;

public class SabnzbdServiceTests : IClassFixture<SabnzbdServiceFixture>
{
    protected readonly SabnzbdServiceFixture _fixture;

    public SabnzbdServiceTests(SabnzbdServiceFixture fixture)
    {
        _fixture = fixture;
        _fixture.ResetMocks();
    }
}
