using System.Net;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Http.DynamicHttpClientSystem;
using Cleanuparr.Infrastructure.Services;
using Cleanuparr.Persistence.Models.Configuration.General;
using Cleanuparr.Shared.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Http;

public sealed class HttpRetrySettingTests
{
    private sealed class FailingHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError) { RequestMessage = request });
        }
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public async Task CachedClient_WhenMaxRetriesSettingChanges_UsesTheNewValue(ushort before, ushort after)
    {
        using FailingHandler server = new();
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton<CertificateValidationService>();
        services.AddDynamicHttpClients();
        services.PostConfigureAll<HttpClientFactoryOptions>(options =>
            options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = server));
        await using ServiceProvider provider = services.BuildServiceProvider();
        IDynamicHttpClientFactory factory = provider.GetRequiredService<IDynamicHttpClientFactory>();
        IHttpClientFactory httpClientFactory = provider.GetRequiredService<IHttpClientFactory>();
        factory.RegisterRetryClient(
            Constants.HttpClientWithRetryName,
            timeout: 100,
            new RetryConfig { MaxRetries = before, ExcludeUnauthorized = true },
            CertificateValidationType.Enabled,
            sendUserAgent: false);
        using HttpClient cached = httpClientFactory.CreateClient(Constants.HttpClientWithRetryName);

        factory.UpdateAllClientsFromGeneralConfig(new GeneralConfig
        {
            HttpTimeout = 100,
            HttpMaxRetries = after,
            HttpCertificateValidation = CertificateValidationType.Enabled,
            HttpSendUserAgent = false,
        });

        using HttpClient client = httpClientFactory.CreateClient(Constants.HttpClientWithRetryName);
        using HttpResponseMessage response = await client.GetAsync("http://localhost/");

        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        server.RequestCount.ShouldBe(after + 1);
    }
}
