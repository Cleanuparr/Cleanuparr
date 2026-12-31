using System.Net;
using Cleanuparr.Shared.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Shouldly;

namespace Cleanuparr.Api.Tests.Controllers;

public sealed class HealthReadinessRouteTests
{
    private const string SecretDescription = "download client qbit-secret at /downloads/secret is down";
    private const string BasePath = "/cleanuparr";

    [Fact]
    public async Task Readiness_WithTrailingSlash_MatchesThePlainAnswerAndHidesDetails()
    {
        using FailingHealthFactory factory = new();
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage plain = await client.GetAsync("/health/ready");
        HttpResponseMessage trailing = await client.GetAsync("/health/ready/");

        await AssertSameMinimalResponseAsync(plain, trailing, HttpStatusCode.ServiceUnavailable, "unhealthy");
    }

    [Fact]
    public async Task HealthRoutes_IgnoreCaseAndTrailingSlash()
    {
        using FailingHealthFactory factory = new();
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage liveness = await client.GetAsync("/health/");
        HttpResponseMessage mixedCaseLiveness = await client.GetAsync("/HeAlTh");

        await AssertSameMinimalResponseAsync(liveness, mixedCaseLiveness, HttpStatusCode.OK, "healthy");

        HttpResponseMessage readiness = await client.GetAsync("/health/ready");
        HttpResponseMessage mixedCaseReadiness = await client.GetAsync("/HeAlTh/ReAdY/");

        await AssertSameMinimalResponseAsync(readiness, mixedCaseReadiness, HttpStatusCode.ServiceUnavailable, "unhealthy");
    }

    [Fact]
    public async Task HealthRoutes_StillWorkUnderBasePath()
    {
        using FailingHealthFactory factory = new(BasePath);
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage liveness = await client.GetAsync("/cleanuparr/health/");
        liveness.StatusCode.ShouldBe(HttpStatusCode.OK);
        liveness.Content.Headers.ContentType!.MediaType.ShouldBe("text/plain");
        (await liveness.Content.ReadAsStringAsync()).ShouldBe("healthy");

        HttpResponseMessage readiness = await client.GetAsync("/cleanuparr/health/ready/");
        readiness.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        readiness.Content.Headers.ContentType!.MediaType.ShouldBe("text/plain");
        string readinessBody = await readiness.Content.ReadAsStringAsync();
        readinessBody.ShouldBe("unhealthy");
        readinessBody.ShouldNotContain("qbit-secret");
        readinessBody.ShouldNotContain("/downloads/secret");
        readinessBody.ShouldNotContain("leaky_readiness");

        HttpResponseMessage mixedCase = await client.GetAsync("/cleanuparr/HEALTH/READY");
        await AssertSameMinimalResponseAsync(readiness, mixedCase, HttpStatusCode.ServiceUnavailable, "unhealthy");
    }

    private static async Task AssertSameMinimalResponseAsync(
        HttpResponseMessage expected,
        HttpResponseMessage actual,
        HttpStatusCode status,
        string body)
    {
        expected.StatusCode.ShouldBe(status);
        actual.StatusCode.ShouldBe(status);
        expected.Content.Headers.ContentType!.MediaType.ShouldBe("text/plain");
        actual.Content.Headers.ContentType!.MediaType.ShouldBe("text/plain");

        string expectedBody = await expected.Content.ReadAsStringAsync();
        string actualBody = await actual.Content.ReadAsStringAsync();

        expectedBody.ShouldBe(body);
        actualBody.ShouldBe(expectedBody);
        actualBody.ShouldNotContain("qbit-secret");
        actualBody.ShouldNotContain("/downloads/secret");
        actualBody.ShouldNotContain("leaky_readiness");
    }

    private sealed class FailingHealthFactory : CustomWebApplicationFactory
    {
        private readonly string? _basePath;

        public FailingHealthFactory(string? basePath = null)
        {
            _basePath = basePath;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            if (_basePath is not null)
            {
                builder.ConfigureAppConfiguration((_, configuration) =>
                {
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        [ConfigurationKeys.BasePath] = _basePath
                    });
                });
            }

            builder.ConfigureServices(services =>
            {
                services.AddHealthChecks()
                    .AddCheck("leaky_readiness", () => HealthCheckResult.Unhealthy(SecretDescription), tags: ["readiness"]);
            });
        }
    }
}
