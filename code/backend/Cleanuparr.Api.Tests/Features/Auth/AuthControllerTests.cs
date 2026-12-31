using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cleanuparr.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Cleanuparr.Api.Tests.Features.Auth;

/// <summary>
/// Integration tests for the authentication flow.
/// Uses a single shared factory to avoid static state conflicts.
/// Tests are ordered to build on each other: setup → login → protected endpoints.
/// </summary>
[Collection("Auth Integration Tests")]
[TestCaseOrderer("Cleanuparr.Api.Tests.PriorityOrderer", "Cleanuparr.Api.Tests")]
public class AuthControllerTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public AuthControllerTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
        _client.DefaultRequestHeaders.Add("X-Setup-Token", _setupToken);
    }

    [Fact, TestPriority(0)]
    public async Task GetStatus_BeforeSetup_ReturnsNotCompleted()
    {
        var response = await _client.GetAsync("/api/auth/status");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("setupCompleted").GetBoolean().ShouldBeFalse();
    }

    [Fact, TestPriority(0)]
    public async Task AuthEndpoints_AlwaysReturnNoCacheHeaders()
    {
        var response = await _client.GetAsync("/api/auth/status");

        response.Headers.CacheControl.ShouldNotBeNull();
        response.Headers.CacheControl!.NoCache.ShouldBeTrue();
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
    }

    [Fact, TestPriority(1)]
    public async Task Setup_CreateAccount_ReturnsCreated()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/setup/account", new
        {
            username = "admin",
            password = "TestPassword123!"
        });

        response.StatusCode.ShouldBe(HttpStatusCode.Created);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("userId").GetString().ShouldNotBeNullOrEmpty();
        _setupToken = body.GetProperty("setupToken").GetString()!;
        _setupToken.ShouldNotBeNullOrEmpty();
    }

    [Fact, TestPriority(2)]
    public async Task Setup_CreateDuplicateAccount_ReturnsConflict()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/setup/account", new
        {
            username = "another",
            password = "TestPassword123!"
        });

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // The next tests share this account and would hit the lockout.
        using IServiceScope scope = _factory.Services.CreateScope();
        UsersContext context = scope.ServiceProvider.GetRequiredService<UsersContext>();
        await context.Users.ExecuteUpdateAsync(setters => setters
            .SetProperty(user => user.FailedLoginAttempts, 0)
            .SetProperty(user => user.LockoutEnd, (DateTimeOffset?)null));
    }

    [Fact, TestPriority(3)]
    public async Task Setup_Generate2FA_ReturnsSecretAndRecoveryCodes()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/setup/2fa/generate", new { });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("secret").GetString().ShouldNotBeNullOrEmpty();
        body.GetProperty("qrCodeUri").GetString().ShouldNotBeNullOrEmpty();
        body.GetProperty("recoveryCodes").GetArrayLength().ShouldBeGreaterThan(0);

        // Store the secret for the next test
        _totpSecret = body.GetProperty("secret").GetString()!;
    }

    [Fact, TestPriority(4)]
    public async Task Setup_Verify2FA_WithValidCode_Succeeds()
    {
        // Generate the secret again when the previous test left none
        if (string.IsNullOrEmpty(_totpSecret))
        {
            var genResponse = await _client.PostAsJsonAsync("/api/auth/setup/2fa/generate", new { });
            var genBody = await genResponse.Content.ReadFromJsonAsync<JsonElement>();
            _totpSecret = genBody.GetProperty("secret").GetString()!;
        }

        var code = GenerateTotpCode(_totpSecret);
        var response = await _client.PostAsJsonAsync("/api/auth/setup/2fa/verify", new { code });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact, TestPriority(5)]
    public async Task Setup_Complete_Succeeds()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/setup/complete", new { });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact, TestPriority(6)]
    public async Task Login_ValidCredentials_RequiresTwoFactor()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/login", new
        {
            username = "admin",
            password = "TestPassword123!"
        });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("requiresTwoFactor").GetBoolean().ShouldBeTrue();
        body.GetProperty("loginToken").GetString().ShouldNotBeNullOrEmpty();
    }

    [Fact, TestPriority(7)]
    public async Task Login_InvalidCredentials_ReturnsUnauthorized()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/login", new
        {
            username = "admin",
            password = "WrongPassword!"
        });

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact, TestPriority(8)]
    public async Task Login_BruteForce_ReturnsRetryAfter()
    {
        await ResetLoginAttemptsAsync();

        HttpResponseMessage failed = await _client.PostAsJsonAsync("/api/auth/login", new
        {
            username = "admin",
            password = "WrongPassword!"
        });

        failed.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        JsonElement failedBody = await failed.Content.ReadFromJsonAsync<JsonElement>();
        failedBody.GetProperty("retryAfterSeconds").GetInt32().ShouldBe(2);

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            UsersContext context = scope.ServiceProvider.GetRequiredService<UsersContext>();
            DateTimeOffset lockoutEnd = DateTimeOffset.UtcNow.AddSeconds(30);
            await context.Users.ExecuteUpdateAsync(setters => setters
                .SetProperty(user => user.LockoutEnd, (DateTimeOffset?)lockoutEnd));
        }

        HttpResponseMessage locked = await _client.PostAsJsonAsync("/api/auth/login", new
        {
            username = "admin",
            password = "WrongPassword!"
        });

        locked.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        JsonElement lockedBody = await locked.Content.ReadFromJsonAsync<JsonElement>();
        int retryAfterSeconds = lockedBody.GetProperty("retryAfterSeconds").GetInt32();
        retryAfterSeconds.ShouldBeGreaterThan(0);
        locked.Headers.RetryAfter.ShouldNotBeNull();
        locked.Headers.RetryAfter!.Delta.ShouldBe(TimeSpan.FromSeconds(retryAfterSeconds));

        await ResetLoginAttemptsAsync();
    }

    private async Task ResetLoginAttemptsAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        UsersContext context = scope.ServiceProvider.GetRequiredService<UsersContext>();
        await context.Users.ExecuteUpdateAsync(setters => setters
            .SetProperty(user => user.FailedLoginAttempts, 0)
            .SetProperty(user => user.LockoutEnd, (DateTimeOffset?)null));
    }

    [Fact, TestPriority(9)]
    public async Task ProtectedEndpoint_WithoutAuth_DeniesAccess()
    {
        var response = await _client.GetAsync("/api/account");

        // 401 (FallbackPolicy) or 403 (SetupGuardMiddleware) - both deny unauthenticated access
        new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden }
            .ShouldContain(response.StatusCode);
    }

    [Fact, TestPriority(10)]
    public async Task HealthEndpoint_WithoutAuth_Returns200()
    {
        var response = await _client.GetAsync("/health");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact, TestPriority(11)]
    public async Task Setup_2FAGenerate_AfterCompletion_IsBlocked()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/setup/2fa/generate", new { });

        // Blocked by middleware (403) or controller defense-in-depth (409)
        new[] { HttpStatusCode.Forbidden, HttpStatusCode.Conflict }
            .ShouldContain(response.StatusCode);
    }

    [Fact, TestPriority(12)]
    public async Task Setup_PlexPin_AfterCompletion_IsBlocked()
    {
        var response = await _client.PostAsync("/api/auth/setup/plex/pin", null);

        // Blocked by middleware (403) or controller defense-in-depth (409)
        new[] { HttpStatusCode.Forbidden, HttpStatusCode.Conflict }
            .ShouldContain(response.StatusCode);
    }

    [Fact, TestPriority(13)]
    public async Task Setup_Complete_AfterCompletion_IsBlocked()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/setup/complete", new { });

        // Blocked by middleware (403) or controller defense-in-depth (409)
        new[] { HttpStatusCode.Forbidden, HttpStatusCode.Conflict }
            .ShouldContain(response.StatusCode);
    }

    [Fact, TestPriority(14)]
    public async Task Login_NotBlockedByMiddleware_AfterSetupEndpointsBlocked()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/login", new
        {
            username = "admin",
            password = "TestPassword123!"
        });

        // Login endpoint must NOT be blocked by the middleware (403).
        // It may return OK (200) or TooManyRequests (429) due to brute force lockout from earlier tests.
        response.StatusCode.ShouldNotBe(HttpStatusCode.Forbidden);
    }

    [Fact, TestPriority(15)]
    public async Task AuthStatus_StillWorks_AfterSetupEndpointsBlocked()
    {
        var response = await _client.GetAsync("/api/auth/status");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("setupCompleted").GetBoolean().ShouldBeTrue();
    }

    [Fact, TestPriority(16)]
    public async Task OidcExchange_WithNonexistentCode_ReturnsNotFound()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/oidc/exchange", new
        {
            code = "nonexistent-one-time-code"
        });

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact, TestPriority(17)]
    public async Task AuthStatus_IncludesOidcFields()
    {
        var response = await _client.GetAsync("/api/auth/status");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        // Verify OIDC fields exist in the response (values depend on shared static DB state)
        body.TryGetProperty("oidcEnabled", out _).ShouldBeTrue();
        body.TryGetProperty("oidcProviderName", out _).ShouldBeTrue();
    }

    private static string _totpSecret = "";
    private static string _setupToken = "";

    private static string GenerateTotpCode(string base32Secret) => TotpTestHelper.GenerateTotpCode(base32Secret);
}
