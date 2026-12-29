using System.Net;
using System.Text;
using System.Text.Json;
using Cleanuparr.StressTests.Driver;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

[Collection("DriverOptions")]
public sealed class SeekerSetupTests
{
    [Fact]
    public async Task Cfsync_scenario_disables_search_and_enables_score_sync()
    {
        ScenarioDescriptor scenario = ScenarioDescriptor.Resolve("cfsync-sonarr");
        DriverOptions options = DriverOptions.Parse(["--scenario", "cfsync-sonarr", "--output", "out", "--items", "1"]).ShouldNotBeNull();

        CapturingHandler handler = new();
        using HttpClient http = new(handler) { BaseAddress = new Uri("http://localhost") };
        await StressDriver.SetupSeekerLikeScenarioAsync(options, scenario, new AppApiClient(http));

        handler.SeekerRequest.ShouldNotBeNull();
        using JsonDocument document = JsonDocument.Parse(handler.SeekerRequest!);
        document.RootElement.GetProperty("searchEnabled").GetBoolean().ShouldBeFalse();
        document.RootElement.GetProperty("proactiveSearchEnabled").GetBoolean().ShouldBeFalse();
        JsonElement instance = document.RootElement.GetProperty("instances")[0];
        instance.GetProperty("useCustomFormatScore").GetBoolean().ShouldBeTrue();
        instance.GetProperty("useCutoff").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task Seeker_scenario_enables_search_and_proactive_search()
    {
        ScenarioDescriptor scenario = ScenarioDescriptor.Resolve("seeker-radarr");
        DriverOptions options = DriverOptions.Parse(["--scenario", "seeker-radarr", "--output", "out", "--items", "1"]).ShouldNotBeNull();

        CapturingHandler handler = new();
        using HttpClient http = new(handler) { BaseAddress = new Uri("http://localhost") };
        await StressDriver.SetupSeekerLikeScenarioAsync(options, scenario, new AppApiClient(http));

        handler.SeekerRequest.ShouldNotBeNull();
        using JsonDocument document = JsonDocument.Parse(handler.SeekerRequest!);
        document.RootElement.GetProperty("searchEnabled").GetBoolean().ShouldBeTrue();
        document.RootElement.GetProperty("proactiveSearchEnabled").GetBoolean().ShouldBeTrue();
        JsonElement instance = document.RootElement.GetProperty("instances")[0];
        instance.GetProperty("useCustomFormatScore").GetBoolean().ShouldBeFalse();
        instance.GetProperty("useCutoff").GetBoolean().ShouldBeTrue();
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        private readonly Guid _instanceId = Guid.NewGuid();
        private bool _created;

        public string? SeekerRequest { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (request.Method == HttpMethod.Get && path.StartsWith("/api/configuration/sonarr", StringComparison.Ordinal))
            {
                return Json(_created
                    ? $$"""{"instances":[{"id":"{{_instanceId}}","name":"stress"}]}"""
                    : """{"instances":[]}""");
            }

            if (request.Method == HttpMethod.Get && path.StartsWith("/api/configuration/radarr", StringComparison.Ordinal))
            {
                return Json(_created
                    ? $$"""{"instances":[{"id":"{{_instanceId}}","name":"stress"}]}"""
                    : """{"instances":[]}""");
            }

            if (request.Method == HttpMethod.Post && path.EndsWith("/instances", StringComparison.Ordinal))
            {
                _created = true;
                return Json("{}");
            }

            if (request.Method == HttpMethod.Put && path == "/api/configuration/seeker")
            {
                SeekerRequest = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
                return Json("{}");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Json(string body)
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
        }
    }
}
