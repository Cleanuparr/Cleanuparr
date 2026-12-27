using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Auth;
using Cleanuparr.Persistence.Models.Configuration.General;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Cleanuparr.Api.Tests.Features.Auth;

[Collection("Auth Integration Tests")]
public class LocalBypassOtherSiteTests : IClassFixture<CustomWebApplicationFactory>, IAsyncLifetime
{
    private const string ApiKey = "0123456789abcdef0123456789abcdef";

    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public LocalBypassOtherSiteTests(CustomWebApplicationFactory factory)
    {
        _factory = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<IStartupFilter, LocalCallerFilter>()));
        _client = _factory.CreateClient();
    }

    public async Task InitializeAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DataContext dataContext = scope.ServiceProvider.GetRequiredService<DataContext>();
        GeneralConfig config = await dataContext.GeneralConfigs.FirstAsync();
        config.Auth.DisableAuthForLocalAddresses = true;
        await dataContext.SaveChangesAsync();

        UsersContext usersContext = scope.ServiceProvider.GetRequiredService<UsersContext>();
        if (!await usersContext.Users.AnyAsync())
        {
            await usersContext.Users.AddAsync(new User
            {
                Username = "admin",
                PasswordHash = "hash",
                TotpSecret = string.Empty,
                ApiKey = ApiKey,
                SetupCompleted = true
            });
            await usersContext.SaveChangesAsync();
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData(null, HttpStatusCode.OK)]
    [InlineData("http://localhost", HttpStatusCode.OK)]
    [InlineData("https://other-site.example", HttpStatusCode.Unauthorized)]
    public async Task Bypass_AppliesToTheOwnSiteOnly(string? origin, HttpStatusCode expected)
    {
        using HttpRequestMessage request = CreateRequest("/api/configuration/general", origin);

        using HttpResponseMessage response = await _client.SendAsync(request);

        response.StatusCode.ShouldBe(expected);
    }

    [Fact]
    public async Task ApiKey_WorksFromAnotherSite()
    {
        using HttpRequestMessage request = CreateRequest("/api/configuration/general", "https://other-site.example");
        request.Headers.Add("X-Api-Key", ApiKey);

        using HttpResponseMessage response = await _client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("http://localhost", true)]
    [InlineData("https://other-site.example", false)]
    public async Task Status_ReportsTheBypassForTheOwnSiteOnly(string origin, bool expected)
    {
        using HttpRequestMessage request = CreateRequest("/api/auth/status", origin);

        using HttpResponseMessage response = await _client.SendAsync(request);

        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("authBypassActive").GetBoolean().ShouldBe(expected);
    }

    [Theory]
    [InlineData("http://127.0.0.1:4200", HttpStatusCode.OK)]
    [InlineData("http://localhost:4200", HttpStatusCode.OK)]
    [InlineData("http://other-site.example:4200", HttpStatusCode.Unauthorized)]
    [InlineData("https://other-site.example", HttpStatusCode.Unauthorized)]
    public async Task Bypass_InDevelopment_AppliesToTheDevServerOnly(string origin, HttpStatusCode expected)
    {
        using WebApplicationFactory<Program> factory = _factory.WithWebHostBuilder(builder => builder.UseEnvironment("Development"));
        using HttpClient client = factory.CreateClient();
        using HttpRequestMessage request = CreateRequest("/api/configuration/general", origin);

        using HttpResponseMessage response = await client.SendAsync(request);

        response.StatusCode.ShouldBe(expected);
    }

    private static HttpRequestMessage CreateRequest(string path, string? origin)
    {
        HttpRequestMessage request = new(HttpMethod.Get, path);
        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        return request;
    }

    private sealed class LocalCallerFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        {
            return app =>
            {
                app.Use((context, nextMiddleware) =>
                {
                    context.Connection.RemoteIpAddress = IPAddress.Loopback;
                    return nextMiddleware();
                });
                next(app);
            };
        }
    }
}
