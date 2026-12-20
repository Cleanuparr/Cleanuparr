using Cleanuparr.Domain.Exceptions;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Sabnzbd;

public class LoginAndHealthCheck_Scenarios : SabnzbdServiceTests
{
    public LoginAndHealthCheck_Scenarios(SabnzbdServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task LoginAsync_ValidatesTheApiKey()
    {
        var sut = _fixture.CreateSut();
        _fixture.ClientWrapper.ValidateApiKeyAsync().Returns(Task.CompletedTask);

        await sut.LoginAsync();

        await _fixture.ClientWrapper.Received(1).ValidateApiKeyAsync();
    }

    [Fact]
    public async Task LoginAsync_RejectedApiKey_Throws()
    {
        var sut = _fixture.CreateSut();
        _fixture.ClientWrapper.ValidateApiKeyAsync().Returns(Task.FromException(new SabnzbdClientException("SABnzbd request failed for mode 'queue': Forbidden API Key Incorrect")));

        await Should.ThrowAsync<SabnzbdClientException>(() => sut.LoginAsync());
    }

    [Fact]
    public async Task HealthCheckAsync_RejectedApiKey_ReportsUnhealthy()
    {
        var sut = _fixture.CreateSut();
        _fixture.ClientWrapper.ValidateApiKeyAsync().Returns(Task.FromException(new SabnzbdClientException("SABnzbd request failed for mode 'queue': Forbidden API Key Incorrect")));

        var result = await sut.HealthCheckAsync();

        result.IsHealthy.ShouldBeFalse();
        result.ErrorMessage.ShouldContain("API Key Incorrect");
    }
}
