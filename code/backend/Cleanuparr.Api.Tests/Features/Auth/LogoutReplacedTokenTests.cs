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
    public async Task Control_ReplacementChainOfTwoRefreshes_EndsWithLogoutOfOriginal()
    {
        string firstRefreshToken = await LoginAsync();
        string secondRefreshToken = await RotateAsync(firstRefreshToken);
        string thirdRefreshToken = await RotateAsync(secondRefreshToken);

        await AssertLoggedOutAsync(await LogoutAsync(firstRefreshToken));

        HttpResponseMessage refresh = await RefreshAsync(thirdRefreshToken);
        refresh.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Logout_WithReplacedToken_LeavesSecondLoginAlive()
    {
        string firstLoginToken = await LoginAsync();
        string secondLoginToken = await LoginAsync();
        string replacementToken = await RotateAsync(firstLoginToken);

        await AssertLoggedOutAsync(await LogoutAsync(firstLoginToken));

        (await RefreshAsync(replacementToken)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await RefreshAsync(secondLoginToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Logout_WithReplacedTokenTwice_AfterNewLogin_LeavesNewLoginAlive()
    {
        string firstLoginToken = await LoginAsync();
        string replacementToken = await RotateAsync(firstLoginToken);

        await AssertLoggedOutAsync(await LogoutAsync(firstLoginToken));

        string newLoginToken = await LoginAsync();

        await AssertLoggedOutAsync(await LogoutAsync(firstLoginToken));

        (await RefreshAsync(newLoginToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Logout_WithRevokedTokenWithoutSessionId_RevokesNothingElse()
    {
        string originalToken = await LoginAsync();
        string replacementToken = await RotateAsync(originalToken);
        await SetSessionIdAsync(originalToken, null);

        await AssertLoggedOutAsync(await LogoutAsync(originalToken));

        (await RefreshAsync(replacementToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Logout_WithReplacedTokenWithoutSessionId_RevokesReplacementAfterFirstRefresh()
    {
        string legacyToken = await LoginAsync();
        await SetSessionIdAsync(legacyToken, null);

        string replacementToken = await RotateAsync(legacyToken);

        await AssertLoggedOutAsync(await LogoutAsync(legacyToken));

        (await RefreshAsync(replacementToken)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Logout_WithReplacedAndReplacementTokens_AfterSecondLogin_LeavesSecondLoginAlive()
    {
        string firstLoginToken = await LoginAsync();
        string replacementToken = await RotateAsync(firstLoginToken);

        await AssertLoggedOutAsync(await LogoutAsync(firstLoginToken));

        string secondLoginToken = await LoginAsync();

        await AssertLoggedOutAsync(await LogoutAsync(replacementToken));

        (await RefreshAsync(secondLoginToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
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

    private async Task<string> RotateAsync(string refreshToken)
    {
        HttpResponseMessage response = await RefreshAsync(refreshToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("refreshToken")
            .GetString()!;
    }

    private async Task<HttpResponseMessage> RefreshAsync(string refreshToken)
    {
        return await _factory.CreateClient().PostAsJsonAsync("/api/auth/refresh", new
        {
            refreshToken
        });
    }

    private async Task<HttpResponseMessage> LogoutAsync(string refreshToken)
    {
        return await _factory.CreateClient().PostAsJsonAsync("/api/auth/logout", new
        {
            refreshToken
        });
    }

    private async Task SetSessionIdAsync(string refreshToken, Guid? sessionId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        UsersContext context = scope.ServiceProvider.GetRequiredService<UsersContext>();
        string tokenHash = HashRefreshToken(refreshToken);
        RefreshToken token = await context.RefreshTokens.SingleAsync(t => t.TokenHash == tokenHash);
        if (sessionId.HasValue)
        {
            await context.Database.ExecuteSqlRawAsync(
                "UPDATE refresh_tokens SET session_id = {0} WHERE id = {1}",
                sessionId.Value,
                token.Id);
        }
        else
        {
            await context.Database.ExecuteSqlRawAsync(
                "UPDATE refresh_tokens SET session_id = NULL WHERE id = {0}",
                token.Id);
        }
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
