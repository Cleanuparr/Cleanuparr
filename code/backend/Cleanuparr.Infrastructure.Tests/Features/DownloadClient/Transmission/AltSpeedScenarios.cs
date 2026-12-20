using Cleanuparr.Infrastructure.Features.DownloadClient.Transmission;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Transmission.API.RPC.Entity;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Transmission;

public class AltSpeedScenarios : TransmissionServiceTests
{
    public AltSpeedScenarios(TransmissionServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task IsAltSpeedLimitActiveAsync_ReportsTheSessionStateAndCachesIt()
    {
        TransmissionService sut = _fixture.CreateSut();
        _fixture.ClientWrapper
            .GetSessionInformationAsync()
            .Returns(new SessionInfo { AlternativeSpeedEnabled = true });

        bool first = await sut.IsAltSpeedLimitActiveAsync();
        bool second = await sut.IsAltSpeedLimitActiveAsync();

        first.ShouldBeTrue();
        second.ShouldBeTrue();
        await _fixture.ClientWrapper.Received(1).GetSessionInformationAsync();
    }

    [Fact]
    public async Task IsAltSpeedLimitActiveAsync_ClientThrows_Rethrows()
    {
        TransmissionService sut = _fixture.CreateSut();
        _fixture.ClientWrapper
            .GetSessionInformationAsync()
            .ThrowsAsync(new InvalidOperationException("unreachable"));

        await Should.ThrowAsync<InvalidOperationException>(() => sut.IsAltSpeedLimitActiveAsync());
    }
}
