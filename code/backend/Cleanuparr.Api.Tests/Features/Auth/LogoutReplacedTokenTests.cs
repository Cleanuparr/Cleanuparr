using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Cleanuparr.Api.Tests.Features.Auth;

[Collection("Auth Integration Tests")]
public sealed class LogoutReplacedTokenTests : IClassFixture<CustomWebApplicationFactory>
{
    private const string Username = "logoutadmin";
    private const string Password = "LogoutPassword123!";

    private readonly CustomWebApplicationFactory _factory;

    public LogoutReplacedTokenTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Logout_WithAlreadyReplacedRefreshToken_RevokesItsReplacement()
    {
        string originalRefreshToken = await LoginAsync();

        HttpResponseMessage rotate = await _factory.CreateClient().PostAsJsonAsync("/api/auth/refresh", new
        {
            refreshToken = originalRefreshToken
        });
        rotate.StatusCode.ShouldBe(HttpStatusCode.OK);
        string replacementRefreshToken = (await rotate.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("refreshToken")
            .GetString()!;

        HttpResponseMessage logout = await _factory.CreateClient().PostAsJsonAsync("/api/auth/logout", new
        {
            refreshToken = originalRefreshToken
        });
        await AssertLoggedOutAsync(logout);

        HttpResponseMessage refreshAfterLogout = await _factory.CreateClient().PostAsJsonAsync("/api/auth/refresh", new
        {
            refreshToken = replacementRefreshToken
        });

        refreshAfterLogout.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Control_Logout_WithActiveToken_RevokesOnlyThatToken()
    {
        string firstRefreshToken = await LoginAsync();
        string secondRefreshToken = await LoginAsync();

        HttpResponseMessage logout = await _factory.CreateClient().PostAsJsonAsync("/api/auth/logout", new
        {
            refreshToken = firstRefreshToken
        });
        await AssertLoggedOutAsync(logout);

        HttpResponseMessage firstRefresh = await _factory.CreateClient().PostAsJsonAsync("/api/auth/refresh", new
        {
            refreshToken = firstRefreshToken
        });
        HttpResponseMessage secondRefresh = await _factory.CreateClient().PostAsJsonAsync("/api/auth/refresh", new
        {
            refreshToken = secondRefreshToken
        });

        firstRefresh.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        secondRefresh.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Control_Logout_WithUnknownToken_LeavesActiveTokensUsable()
    {
        string refreshToken = await LoginAsync();

        HttpResponseMessage logout = await _factory.CreateClient().PostAsJsonAsync("/api/auth/logout", new
        {
            refreshToken = "unknown-refresh-token"
        });
        await AssertLoggedOutAsync(logout);

        HttpResponseMessage refresh = await _factory.CreateClient().PostAsJsonAsync("/api/auth/refresh", new
        {
            refreshToken
        });

        refresh.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Control_Logout_WithExpiredRevokedToken_LeavesActiveTokensUsable()
    {
        string originalRefreshToken = await LoginAsync();

        HttpResponseMessage rotate = await _factory.CreateClient().PostAsJsonAsync("/api/auth/refresh", new
        {
            refreshToken = originalRefreshToken
        });
        rotate.StatusCode.ShouldBe(HttpStatusCode.OK);
        string replacementRefreshToken = (await rotate.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("refreshToken")
            .GetString()!;

        await ExpireTokenAsync(originalRefreshToken);

        HttpResponseMessage logout = await _factory.CreateClient().PostAsJsonAsync("/api/auth/logout", new
        {
            refreshToken = originalRefreshToken
        });
        await AssertLoggedOutAsync(logout);

        HttpResponseMessage refresh = await _factory.CreateClient().PostAsJsonAsync("/api/auth/refresh", new
        {
            refreshToken = replacementRefreshToken
        });

        refresh.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private async Task<string> LoginAsync()
    {
        HttpClient client = _factory.CreateClient();

        if (!await HasUserAsync())
        {
            HttpResponseMessage create = await client.PostAsJsonAsync("/api/auth/setup/account", new
            {
                username = Username,
                password = Password
            });
            create.StatusCode.ShouldBe(HttpStatusCode.Created);

            HttpResponseMessage complete = await client.PostAsJsonAsync("/api/auth/setup/complete", new { });
            complete.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        HttpResponseMessage login = await client.PostAsJsonAsync("/api/auth/login", new
        {
            username = Username,
            password = Password
        });
        login.StatusCode.ShouldBe(HttpStatusCode.OK);

        return (await login.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("tokens")
            .GetProperty("refreshToken")
            .GetString()!;
    }

    private async Task<bool> HasUserAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        UsersContext context = scope.ServiceProvider.GetRequiredService<UsersContext>();
        return await context.Users.AnyAsync();
    }

    private async Task ExpireTokenAsync(string refreshToken)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        UsersContext context = scope.ServiceProvider.GetRequiredService<UsersContext>();
        string tokenHash = HashRefreshToken(refreshToken);
        RefreshToken token = await context.RefreshTokens.SingleAsync(t => t.TokenHash == tokenHash);
        token.ExpiresAt = DateTimeOffset.UtcNow.AddDays(-1);
        await context.SaveChangesAsync();
    }

    private static async Task AssertLoggedOutAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("message").GetString().ShouldBe("Logged out");
    }

    private static string HashRefreshToken(string token)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(token);
        byte[] hash = SHA256.HashData(bytes);
        return Convert.ToBase64String(hash);
    }
}
