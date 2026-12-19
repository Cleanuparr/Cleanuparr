using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Transmission;

public class TransmissionServiceDCTests : IClassFixture<TransmissionServiceFixture>
{
    protected readonly TransmissionServiceFixture _fixture;

    public TransmissionServiceDCTests(TransmissionServiceFixture fixture)
    {
        _fixture = fixture;
        _fixture.ResetMocks();
    }
}
