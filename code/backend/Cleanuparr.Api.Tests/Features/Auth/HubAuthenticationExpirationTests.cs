using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text.Json;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Infrastructure.Features.Auth;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Auth;
using Cleanuparr.Persistence.Models.Configuration.General;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Shouldly;

namespace Cleanuparr.Api.Tests.Features.Auth;

[Collection("Auth Integration Tests")]
public sealed class HubAuthenticationExpirationTests
{
    private const string Username = "hubadmin";
    private const string Password = "HubPassword123!";

    [Fact]
    public async Task LiveConnection_ClosesWhenAccessTokenExpires()
    {
        string configDir = CreateConfigDirectory();

        try
        {
            using StartupWebApplicationFactory factory = new(configDir);
            using HttpClient http = factory.CreateClient();
            Guid userId = await SetupAccountAsync(http);
            byte[] signingKey = File.ReadAllBytes(Path.Combine(configDir, "jwt-key.bin"));

            string accessToken = SignAccessToken(signingKey, userId, DateTime.UtcNow.AddSeconds(10));
            WebSocketClient webSocketClient = factory.Server.CreateWebSocketClient();
            Uri uri = new($"ws://localhost/api/hubs/app?access_token={Uri.EscapeDataString(accessToken)}");

            await using SignalRTestClient hub = await SignalRTestClient.ConnectAsync(webSocketClient, uri);
            await InvokeGetRecentLogsAsync(hub, 1);

            bool closed = await hub.WaitForCloseAsync(TimeSpan.FromSeconds(20));

            closed.ShouldBeTrue();
            await AssertTokenEventuallyRejectedAsync(http, accessToken);
        }
        finally
        {
            DeleteConfigDirectory(configDir);
        }
    }

    [Fact]
    public async Task LiveConnection_ThroughApiKey_StaysOpen()
    {
        string configDir = CreateConfigDirectory();

        try
        {
            using StartupWebApplicationFactory factory = new(configDir);
            using HttpClient http = factory.CreateClient();
            await SetupAccountAsync(http);
            string apiKey = await ReadApiKeyAsync(factory);

            WebSocketClient webSocketClient = factory.Server.CreateWebSocketClient();
            Uri uri = new($"ws://localhost/api/hubs/app?apikey={Uri.EscapeDataString(apiKey)}");

            await using SignalRTestClient hub = await SignalRTestClient.ConnectAsync(webSocketClient, uri);
            await InvokeGetRecentLogsAsync(hub, 1);
            await Task.Delay(TimeSpan.FromSeconds(2));
            await InvokeGetRecentLogsAsync(hub, 2);

            (await hub.WaitForCloseAsync(TimeSpan.FromMilliseconds(250))).ShouldBeFalse();
        }
        finally
        {
            DeleteConfigDirectory(configDir);
        }
    }

    [Fact]
    public async Task LiveConnection_ThroughTrustedNetwork_StaysOpen()
    {
        string configDir = CreateConfigDirectory();

        try
        {
            using StartupWebApplicationFactory factory = new(configDir);
            using HttpClient http = factory.CreateClient();
            await SetupAccountAsync(http);
            await EnableTrustedNetworkAsync(factory);

            WebSocketClient webSocketClient = factory.Server.CreateWebSocketClient();
            webSocketClient.ConfigureRequest = request =>
                request.HttpContext.Connection.RemoteIpAddress = IPAddress.Loopback;
            Uri uri = new("ws://localhost/api/hubs/app");

            await using SignalRTestClient hub = await SignalRTestClient.ConnectAsync(webSocketClient, uri);
            await InvokeGetRecentLogsAsync(hub, 1);
            await Task.Delay(TimeSpan.FromSeconds(2));
            await InvokeGetRecentLogsAsync(hub, 2);

            (await hub.WaitForCloseAsync(TimeSpan.FromMilliseconds(250))).ShouldBeFalse();
        }
        finally
        {
            DeleteConfigDirectory(configDir);
        }
    }

    private static async Task<Guid> SetupAccountAsync(HttpClient http)
    {
        HttpResponseMessage create = await http.PostAsJsonAsync("/api/auth/setup/account", new
        {
            username = Username,
            password = Password
        });
        create.StatusCode.ShouldBe(HttpStatusCode.Created);
        Guid userId = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("userId").GetGuid();

        HttpResponseMessage complete = await http.PostAsJsonAsync("/api/auth/setup/complete", new { });
        complete.StatusCode.ShouldBe(HttpStatusCode.OK);

        return userId;
    }

    private static async Task<string> ReadApiKeyAsync(StartupWebApplicationFactory factory)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        UsersContext context = scope.ServiceProvider.GetRequiredService<UsersContext>();
        User user = await context.Users.FirstAsync();
        return user.ApiKey;
    }

    private static async Task EnableTrustedNetworkAsync(StartupWebApplicationFactory factory)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        DataContext context = scope.ServiceProvider.GetRequiredService<DataContext>();
        GeneralConfig config = await context.GeneralConfigs.FirstAsync();
        config.Auth.DisableAuthForLocalAddresses = true;
        config.Auth.TrustedNetworks = [];
        await context.SaveChangesAsync();
    }

    private static async Task InvokeGetRecentLogsAsync(SignalRTestClient hub, int invocationId)
    {
        string invocation = $"{{\"type\":1,\"invocationId\":\"{invocationId}\",\"target\":\"GetRecentLogs\",\"arguments\":[]}}";
        await hub.SendMessageAsync(invocation);
        await hub.WaitForMessageAsync(
            message => message.Contains("\"LogsReceived\"", StringComparison.Ordinal),
            TimeSpan.FromSeconds(15));
    }

    private static async Task AssertTokenEventuallyRejectedAsync(HttpClient http, string accessToken)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(60);
        HttpStatusCode status = HttpStatusCode.OK;

        while (DateTime.UtcNow < deadline)
        {
            using HttpRequestMessage request = new(HttpMethod.Get, "/api/configuration/general");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using HttpResponseMessage response = await http.SendAsync(request);
            status = response.StatusCode;

            if (status == HttpStatusCode.Unauthorized)
            {
                break;
            }

            await Task.Delay(250);
        }

        status.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private static string SignAccessToken(byte[] signingKey, Guid userId, DateTime expiresUtc)
    {
        Claim[] claims =
        [
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(ClaimTypes.Name, Username),
            new Claim(JwtService.TokenTypeClaim, JwtService.AccessTokenType)
        ];
        SigningCredentials credentials = new(
            new SymmetricSecurityKey(signingKey),
            SecurityAlgorithms.HmacSha256);
        JwtSecurityToken token = new(
            issuer: "Cleanuparr",
            audience: "Cleanuparr",
            claims: claims,
            expires: expiresUtc,
            signingCredentials: credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static string CreateConfigDirectory()
    {
        string configDir = Path.Combine(Path.GetTempPath(), $"cleanuparr-hub-expiration-{Guid.NewGuid():N}");
        Directory.CreateDirectory(configDir);
        return configDir;
    }

    private static void DeleteConfigDirectory(string configDir)
    {
        if (Directory.Exists(configDir))
        {
            Directory.Delete(configDir, recursive: true);
        }
    }
}
