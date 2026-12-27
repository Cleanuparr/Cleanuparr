using System.Net;
using Cleanuparr.Domain.Entities.HealthCheck;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient.Transmission;
using Cleanuparr.Infrastructure.Http;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient;

/// <summary>
/// Uses the public constructor, since the test constructor skips the FLM.Transmission client.
/// </summary>
public sealed class TransmissionServiceHttpAuthTests
{
    private static (TransmissionService service, FakeHttpMessageHandler handler) CreateService(
        HttpAuthType httpAuthType,
        string? username = "user",
        string? password = "pass")
    {
        FakeHttpMessageHandler handler = new();
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"result":"success","arguments":{}}""")
        }));

        DownloadClientConfig config = new()
        {
            Id = Guid.NewGuid(),
            Name = "transmission",
            TypeName = DownloadClientTypeName.Transmission,
            Type = DownloadClientType.Torrent,
            Host = new Uri("http://localhost:9091"),
            HttpAuthType = httpAuthType,
            Username = username,
            Password = password,
        };

        IDynamicHttpClientProvider httpClientProvider = Substitute.For<IDynamicHttpClientProvider>();
        httpClientProvider.CreateClient(Arg.Any<DownloadClientConfig>()).Returns(new HttpClient(handler));

        TransmissionService service = new(
            NullLogger<TransmissionService>.Instance,
            httpClientProvider,
            config);

        return (service, handler);
    }

    [Fact]
    public async Task LoginAsync_InBasicMode_SendsBasicHeader()
    {
        (TransmissionService service, FakeHttpMessageHandler handler) = CreateService(HttpAuthType.Basic);

        await service.LoginAsync();

        handler.CapturedRequests[0].Headers.Authorization!.Scheme.ShouldBe("Basic");
    }

    [Fact]
    public async Task LoginAsync_InDigestMode_SendsNoManualHeader()
    {
        (TransmissionService service, FakeHttpMessageHandler handler) = CreateService(HttpAuthType.Digest);

        await service.LoginAsync();

        handler.CapturedRequests[0].Headers.Authorization.ShouldBeNull();
    }

    [Fact]
    public async Task HealthCheckAsync_WithoutCredentials_AddressContaining401IsNotHealthy()
    {
        (TransmissionService service, FakeHttpMessageHandler handler) = CreateService(HttpAuthType.Basic, null, null);
        handler.SetupThrow(new HttpRequestException("Connection refused (nas401.local:4010)"));

        HealthCheckResult result = await service.HealthCheckAsync();

        result.IsHealthy.ShouldBeFalse();
    }

    [Fact]
    public async Task HealthCheckAsync_WithoutCredentials_UnauthorizedAnswerIsHealthy()
    {
        (TransmissionService service, FakeHttpMessageHandler handler) = CreateService(HttpAuthType.Basic, null, null);
        handler.SetupResponse(HttpStatusCode.Unauthorized);

        HealthCheckResult result = await service.HealthCheckAsync();

        result.IsHealthy.ShouldBeTrue();
    }

    [Fact]
    public async Task HealthCheckAsync_WithWrongCredentials_IsNotHealthy()
    {
        (TransmissionService service, FakeHttpMessageHandler handler) = CreateService(HttpAuthType.Basic);
        handler.SetupResponse(HttpStatusCode.Unauthorized);

        HealthCheckResult result = await service.HealthCheckAsync();

        result.IsHealthy.ShouldBeFalse();
    }
}
