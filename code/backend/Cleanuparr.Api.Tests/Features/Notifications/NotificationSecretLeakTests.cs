using System.Net;
using System.Net.Http.Json;
using Cleanuparr.Api.Tests.TestHelpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace Cleanuparr.Api.Tests.Features.Notifications;

public class NotificationSecretLeakTests
{
    [Fact]
    public async Task Webhook_MalformedHeader_RepliesWithPositionWithoutHeaderText()
    {
        using NotificationTestFactory factory = new();
        using HttpClient client = await TestApiClient.CreateAuthenticatedClientAsync(factory);
        const string secret = "secret-token-without-colon";

        HttpResponseMessage response = await client.PostAsJsonAsync("/api/configuration/notification_providers/webhook", new
        {
            name = "webhook-leak",
            url = "http://hooks.example.com/hook",
            method = "Post",
            headers = new[] { "X-Good: value", secret },
            isEnabled = true,
        });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string body = await response.Content.ReadAsStringAsync();
        body.ShouldContain("Header 2 must use the format 'Name: Value'");
        body.ShouldNotContain(secret);
        factory.Logs.Entries.ShouldNotContain(entry => entry.Contains(secret));
        factory.Logs.Entries.ShouldContain(entry => entry.Contains("Header 2 must use the format 'Name: Value'"));
    }

    private sealed class NotificationTestFactory : CustomWebApplicationFactory
    {
        public CapturingLoggerProvider Logs { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureServices(services =>
            {
                services.AddSingleton<ILoggerProvider>(Logs);
            });
        }
    }
}
