using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Notifications.Apprise;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration.Notification;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using NSubstitute;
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

    [Fact]
    public async Task Apprise_UrlPassword_IsMaskedAndKeptAcrossSaveAndTest()
    {
        using NotificationTestFactory factory = new();
        using HttpClient client = await TestApiClient.CreateAuthenticatedClientAsync(factory);
        string name = $"apprise-leak-{Guid.NewGuid():N}";

        HttpResponseMessage create = await client.PostAsJsonAsync("/api/configuration/notification_providers/apprise", new
        {
            name,
            mode = "Api",
            url = "http://user:p%40ss%3Aword@localhost:9300/old",
            key = "apprise-key",
            isEnabled = true,
        });
        create.StatusCode.ShouldBe(HttpStatusCode.Created);
        JsonElement created = await create.Content.ReadFromJsonAsync<JsonElement>();
        Guid id = created.GetProperty("id").GetGuid();
        created.GetProperty("configuration").GetProperty("url").GetString()
            .ShouldBe("http://user:••••••••@localhost:9300/old");

        HttpResponseMessage list = await client.GetAsync("/api/configuration/notification_providers");
        string listBody = await list.Content.ReadAsStringAsync();
        listBody.ShouldNotContain("p%40ss");
        listBody.ShouldNotContain("word");

        HttpResponseMessage update = await client.PutAsJsonAsync($"/api/configuration/notification_providers/apprise/{id}", new
        {
            name,
            mode = "Api",
            url = "http://user:••••••••@localhost:9300/new",
            key = "••••••••",
            isEnabled = true,
        });
        update.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonElement updated = await update.Content.ReadFromJsonAsync<JsonElement>();
        updated.GetProperty("configuration").GetProperty("url").GetString()
            .ShouldBe("http://user:••••••••@localhost:9300/new");

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            DataContext dataContext = scope.ServiceProvider.GetRequiredService<DataContext>();
            AppriseConfig stored = (await dataContext.NotificationConfigs
                .AsNoTracking()
                .Include(p => p.AppriseConfiguration)
                .FirstAsync(p => p.Id == id)).AppriseConfiguration!;
            stored.Url.ShouldBe("http://user:p%40ss%3Aword@localhost:9300/new");
            stored.Key.ShouldBe("apprise-key");
        }

        HttpResponseMessage test = await client.PostAsJsonAsync("/api/configuration/notification_providers/apprise/test", new
        {
            mode = "Api",
            url = "http://user:••••••••@localhost:9300/new",
            key = "••••••••",
            providerId = id,
        });
        test.StatusCode.ShouldBe(HttpStatusCode.OK);
        await factory.Proxy.Received(1).SendNotification(
            Arg.Any<ApprisePayload>(),
            Arg.Is<AppriseConfig>(config =>
                config.Url == "http://user:p%40ss%3Aword@localhost:9300/new" &&
                config.Key == "apprise-key"));

        HttpResponseMessage changed = await client.PutAsJsonAsync($"/api/configuration/notification_providers/apprise/{id}", new
        {
            name,
            mode = "Api",
            url = "http://user:••••••••@localhost:9301/new",
            key = "apprise-key",
            isEnabled = true,
        });
        changed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await changed.Content.ReadAsStringAsync())
            .ShouldContain("Enter the password again, because the server address changed");

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            DataContext dataContext = scope.ServiceProvider.GetRequiredService<DataContext>();
            AppriseConfig stored = (await dataContext.NotificationConfigs
                .AsNoTracking()
                .Include(p => p.AppriseConfiguration)
                .FirstAsync(p => p.Id == id)).AppriseConfiguration!;
            stored.Url.ShouldBe("http://user:p%40ss%3Aword@localhost:9300/new");
        }
    }

    [Fact]
    public async Task Apprise_CliModeUpdate_UrlPasswordForChangedHost_ReturnsBadRequest()
    {
        using NotificationTestFactory factory = new();
        using HttpClient client = await TestApiClient.CreateAuthenticatedClientAsync(factory);
        string name = $"apprise-cli-leak-{Guid.NewGuid():N}";

        HttpResponseMessage create = await client.PostAsJsonAsync("/api/configuration/notification_providers/apprise", new
        {
            name,
            mode = "Api",
            url = "http://user:p%40ss%3Aword@localhost:9300/old",
            key = "apprise-key",
            isEnabled = true,
        });
        create.StatusCode.ShouldBe(HttpStatusCode.Created);
        Guid id = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        HttpResponseMessage update = await client.PutAsJsonAsync($"/api/configuration/notification_providers/apprise/{id}", new
        {
            name,
            mode = "Cli",
            url = "http://user:••••••••@other.example.com:9300/new",
            key = "apprise-key",
            serviceUrls = "discord://webhook_id/webhook_token",
            isEnabled = true,
        });
        update.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await update.Content.ReadAsStringAsync())
            .ShouldContain("Enter the password again, because the server address changed");

        using IServiceScope scope = factory.Services.CreateScope();
        DataContext dataContext = scope.ServiceProvider.GetRequiredService<DataContext>();
        AppriseConfig stored = (await dataContext.NotificationConfigs
            .AsNoTracking()
            .Include(p => p.AppriseConfiguration)
            .FirstAsync(p => p.Id == id)).AppriseConfiguration!;
        stored.Url.ShouldBe("http://user:p%40ss%3Aword@localhost:9300/old");
        stored.Mode.ShouldBe(AppriseMode.Api);
    }

    private sealed class NotificationTestFactory : CustomWebApplicationFactory
    {
        public IAppriseProxy Proxy { get; } = Substitute.For<IAppriseProxy>();
        public CapturingLoggerProvider Logs { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            Proxy.SendNotification(Arg.Any<ApprisePayload>(), Arg.Any<AppriseConfig>()).Returns(Task.CompletedTask);

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IAppriseProxy>();
                services.AddSingleton(Proxy);
                services.AddSingleton<ILoggerProvider>(Logs);
            });
        }
    }
}
