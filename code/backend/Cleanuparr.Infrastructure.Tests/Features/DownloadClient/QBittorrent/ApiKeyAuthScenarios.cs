using Cleanuparr.Domain.Entities.HealthCheck;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using Cleanuparr.Persistence.Models.Configuration;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.QBittorrent;

public class ApiKeyAuthScenarios : QBitServiceTests
{
    public ApiKeyAuthScenarios(QBitServiceFixture fixture) : base(fixture)
    {
    }

    private static DownloadClientConfig CreateApiKeyConfig() => new()
    {
        Id = Guid.NewGuid(),
        Name = "Test Client",
        TypeName = DownloadClientTypeName.qBittorrent,
        Type = DownloadClientType.Torrent,
        Enabled = true,
        Host = new Uri("http://localhost:8080"),
        ApiKey = "qbt_abcdefghijklmnopqrstuvwxyz12",
        UrlBase = ""
    };

    [Fact]
    public void Constructor_ApiKeyConfigured_SetsBearerAuthorizationHeader()
    {
        // Arrange
        HttpClient httpClient = new();
        _fixture.HttpClientProvider.CreateClient(Arg.Any<DownloadClientConfig>()).Returns(httpClient);
        DownloadClientConfig config = CreateApiKeyConfig();

        // Act
        using QBitService sut = new(
            _fixture.Logger,
            _fixture.DryRunInterceptor,
            _fixture.HttpClientProvider,
            config
        );

        // Assert
        httpClient.DefaultRequestHeaders.Authorization.ShouldNotBeNull();
        httpClient.DefaultRequestHeaders.Authorization.Scheme.ShouldBe("Bearer");
        httpClient.DefaultRequestHeaders.Authorization.Parameter.ShouldBe(config.ApiKey);
    }

    [Fact]
    public void Constructor_WhitespaceApiKey_DoesNotSetAuthorizationHeader()
    {
        // Arrange
        HttpClient httpClient = new();
        _fixture.HttpClientProvider.CreateClient(Arg.Any<DownloadClientConfig>()).Returns(httpClient);
        DownloadClientConfig config = CreateApiKeyConfig();
        config.ApiKey = "   ";

        // Act
        using QBitService sut = new(
            _fixture.Logger,
            _fixture.DryRunInterceptor,
            _fixture.HttpClientProvider,
            config
        );

        // Assert
        httpClient.DefaultRequestHeaders.Authorization.ShouldBeNull();
    }

    [Fact]
    public async Task LoginAsync_CredentialsConfigured_LogsIn()
    {
        // Arrange
        DownloadClientConfig config = CreateApiKeyConfig();
        config.ApiKey = null;
        config.Username = "admin";
        config.Password = "admin";
        QBitService sut = _fixture.CreateSut(config);

        // Act
        await sut.LoginAsync();

        // Assert
        await _fixture.ClientWrapper
            .Received(1)
            .LoginAsync(config.Username, config.Password);
    }

    [Fact]
    public async Task HealthCheckAsync_CredentialsConfigured_LogsInAndReportsHealthy()
    {
        // Arrange
        DownloadClientConfig config = CreateApiKeyConfig();
        config.ApiKey = null;
        config.Username = "admin";
        config.Password = "admin";
        QBitService sut = _fixture.CreateSut(config);

        // Act
        HealthCheckResult result = await sut.HealthCheckAsync();

        // Assert
        result.IsHealthy.ShouldBeTrue();
        await _fixture.ClientWrapper
            .Received(1)
            .LoginAsync(config.Username, config.Password);
        await _fixture.ClientWrapper
            .DidNotReceive()
            .GetAlternativeSpeedLimitsEnabledAsync();
    }

    [Fact]
    public async Task HealthCheckAsync_WhitespaceApiKey_UsesCredentials()
    {
        // Arrange
        DownloadClientConfig config = CreateApiKeyConfig();
        config.ApiKey = "   ";
        config.Username = "admin";
        config.Password = "admin";
        QBitService sut = _fixture.CreateSut(config);

        // Act
        HealthCheckResult result = await sut.HealthCheckAsync();

        // Assert
        result.IsHealthy.ShouldBeTrue();
        await _fixture.ClientWrapper
            .Received(1)
            .LoginAsync(config.Username, config.Password);
        await _fixture.ClientWrapper
            .DidNotReceive()
            .GetAlternativeSpeedLimitsEnabledAsync();
    }

    [Fact]
    public async Task LoginAsync_ApiKeyConfigured_SkipsLogin()
    {
        // Arrange
        QBitService sut = _fixture.CreateSut(CreateApiKeyConfig());

        // Act
        await sut.LoginAsync();

        // Assert
        await _fixture.ClientWrapper
            .DidNotReceive()
            .LoginAsync(Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task HealthCheckAsync_ApiKeyConfigured_ChecksAlternativeSpeedLimitsEndpoint()
    {
        // Arrange
        QBitService sut = _fixture.CreateSut(CreateApiKeyConfig());
        _fixture.ClientWrapper.GetAlternativeSpeedLimitsEnabledAsync().Returns(false);

        // Act
        var result = await sut.HealthCheckAsync();

        // Assert
        result.IsHealthy.ShouldBeTrue();
        await _fixture.ClientWrapper.Received(1).GetAlternativeSpeedLimitsEnabledAsync();
        await _fixture.ClientWrapper
            .DidNotReceive()
            .LoginAsync(Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task HealthCheckAsync_ApiKeyConfigured_EndpointThrows_ReportsUnhealthy()
    {
        // Arrange
        QBitService sut = _fixture.CreateSut(CreateApiKeyConfig());
        _fixture.ClientWrapper
            .GetAlternativeSpeedLimitsEnabledAsync()
            .ThrowsAsync(new HttpRequestException("403 Forbidden"));

        // Act
        var result = await sut.HealthCheckAsync();

        // Assert
        result.IsHealthy.ShouldBeFalse();
        await _fixture.ClientWrapper
            .DidNotReceive()
            .LoginAsync(Arg.Any<string>(), Arg.Any<string>());
    }
}
