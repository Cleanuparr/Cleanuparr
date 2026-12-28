using System.Net;
using System.Net.Http.Json;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Infrastructure.Http;
using Cleanuparr.Persistence.Models.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace Cleanuparr.Api.Tests.Features.DownloadClient;

public class DownloadClientSecretLeakTests
{
    [Fact]
    public async Task Sabnzbd_ErrorPageEchoesApiKey_LogsAndRepliesWithoutKey()
    {
        const string apiKey = "s3cr3t+key/1=";
        const string encodedKey = "s3cr3t%2Bkey%2F1%3D";
        using TestFactory factory = new(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent($"proxy page /api?mode=queue&apikey={encodedKey} raw {apiKey}")
        });
        using HttpClient client = await TestApiClient.CreateAuthenticatedClientAsync(factory);

        HttpResponseMessage response = await client.PostAsJsonAsync("/api/configuration/download_client/test", new
        {
            typeName = "Sabnzbd",
            name = "sab-leak",
            host = "http://sab.test:8080",
            apiKey,
        });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string body = await response.Content.ReadAsStringAsync();
        body.ShouldNotContain(apiKey);
        body.ShouldNotContain(encodedKey);
        body.ShouldContain("***");
        factory.Logs.Entries.ShouldNotContain(entry => entry.Contains(apiKey) || entry.Contains(encodedKey));
        factory.Logs.Entries.ShouldContain(entry => entry.Contains("***"));
    }

    [Fact]
    public async Task UTorrent_UnreadableTokenPage_LogsStatusAndLengthWithoutToken()
    {
        const string html = "<html><body>unexpected page token=top-secret-token</body></html>";
        using TestFactory factory = new(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(html),
        });
        using HttpClient client = await TestApiClient.CreateAuthenticatedClientAsync(factory);

        HttpResponseMessage response = await client.PostAsJsonAsync("/api/configuration/download_client/test", new
        {
            typeName = "uTorrent",
            name = "ut-leak",
            host = "http://ut.test:8080",
            username = "admin",
            password = "password",
        });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string body = await response.Content.ReadAsStringAsync();
        body.ShouldNotContain("top-secret-token");
        factory.Logs.Entries.ShouldNotContain(entry => entry.Contains("top-secret-token"));
        factory.Logs.Entries.ShouldContain(entry => entry.Contains($"response body length {html.Length}"));
    }

    private sealed class TestFactory : CustomWebApplicationFactory
    {
        private readonly StubHttpClientProvider _httpClientProvider;
        private readonly CapturingLoggerProvider _logs = new();

        public TestFactory(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            _httpClientProvider = new StubHttpClientProvider(new StubHandler(respond));
        }

        public CapturingLoggerProvider Logs => _logs;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(TimeProvider.System);
                services.RemoveAll<IDynamicHttpClientProvider>();
                services.AddSingleton<IDynamicHttpClientProvider>(_httpClientProvider);
                services.AddSingleton<ILoggerProvider>(_logs);
            });
        }
    }

    private sealed class StubHttpClientProvider : IDynamicHttpClientProvider
    {
        private readonly HttpMessageHandler _handler;

        public StubHttpClientProvider(HttpMessageHandler handler)
        {
            _handler = handler;
        }

        public HttpClient CreateClient(DownloadClientConfig downloadClientConfig) => new(_handler, disposeHandler: false);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            _respond = respond;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_respond(request));
    }
}
