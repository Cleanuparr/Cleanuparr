using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cleanuparr.Infrastructure.Features.Auth;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Auth;
using Cleanuparr.Shared.Helpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;

namespace Cleanuparr.Api.Tests.Features.Auth;

/// <summary>
/// Integration tests for the OIDC authentication flow.
/// Uses a mock IOidcAuthService to simulate IdP behavior.
/// Tests are ordered to build on each other: setup → enable OIDC → test flow.
/// </summary>
[Collection("Auth Integration Tests")]
[TestCaseOrderer("Cleanuparr.Api.Tests.PriorityOrderer", "Cleanuparr.Api.Tests")]
public class OidcAuthControllerTests : IClassFixture<OidcAuthControllerTests.OidcWebApplicationFactory>
{
    private readonly HttpClient _client;
    private readonly OidcWebApplicationFactory _factory;

    public OidcAuthControllerTests(OidcWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false // We want to inspect redirects
        });
    }

    [Fact, TestPriority(0)]
    public async Task OidcStart_BeforeSetup_ReturnsBadRequest()
    {
        var response = await _client.PostAsync("/api/auth/oidc/start", null);

        // OIDC start is on /api/auth/ path (not blocked by SetupGuardMiddleware)
        // but the controller returns BadRequest because OIDC is not configured
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact, TestPriority(1)]
    public async Task Setup_CreateAccountAndComplete()
    {
        // Create account
        var createResponse = await _client.PostAsJsonAsync("/api/auth/setup/account", new
        {
            username = "admin",
            password = "TestPassword123!"
        });
        createResponse.StatusCode.ShouldBe(HttpStatusCode.Created);

        // Complete setup (skip 2FA for this test suite)
        var completeResponse = await _client.PostAsJsonAsync("/api/auth/setup/complete", new { });
        completeResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact, TestPriority(2)]
    public async Task OidcStart_WhenDisabled_ReturnsBadRequest()
    {
        var response = await _client.PostAsync("/api/auth/oidc/start", null);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("detail").GetString()!.ShouldContain("OIDC is not enabled");
        body.GetProperty("traceId").GetString().ShouldNotBeNullOrEmpty();
    }

    [Fact, TestPriority(3)]
    public async Task OidcExchange_WhenDisabled_ReturnsNotFound()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/oidc/exchange", new
        {
            code = "some-random-code"
        });

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact, TestPriority(4)]
    public async Task OidcCallback_WithErrorParam_RedirectsToLoginWithError()
    {
        var response = await _client.GetAsync("/api/auth/oidc/callback?error=access_denied");

        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var location = response.Headers.Location?.ToString();
        location.ShouldNotBeNull();
        location.ShouldContain("/auth/login");
        location.ShouldContain("oidc_error=provider_error");
    }

    [Fact, TestPriority(5)]
    public async Task OidcCallback_WithoutCodeOrState_RedirectsToLoginWithError()
    {
        var response = await _client.GetAsync("/api/auth/oidc/callback");

        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var location = response.Headers.Location?.ToString();
        location.ShouldNotBeNull();
        location.ShouldContain("oidc_error=invalid_request");
    }

    [Fact, TestPriority(6)]
    public async Task OidcCallback_WithOnlyCode_RedirectsToLoginWithError()
    {
        var response = await _client.GetAsync("/api/auth/oidc/callback?code=some-code");

        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var location = response.Headers.Location?.ToString();
        location.ShouldNotBeNull();
        location.ShouldContain("oidc_error=invalid_request");
    }

    [Fact, TestPriority(7)]
    public async Task OidcCallback_WithInvalidState_RedirectsToLoginWithError()
    {
        await _factory.EnableOidcAsync();

        // Even with code and state, if the state is invalid the mock will return failure
        var response = await _client.GetAsync("/api/auth/oidc/callback?code=some-code&state=invalid-state");

        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var location = response.Headers.Location?.ToString();
        location.ShouldNotBeNull();
        location.ShouldContain("oidc_error=authentication_failed");
    }

    [Fact, TestPriority(8)]
    public async Task EnableOidcConfig_ViaDirectDbUpdate()
    {
        // Simulate enabling OIDC via direct DB manipulation (since we'd normally do this through settings UI)
        await _factory.EnableOidcAsync();

        // Verify auth status reflects OIDC enabled
        var response = await _client.GetAsync("/api/auth/status");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("oidcEnabled").GetBoolean().ShouldBeTrue();
        body.GetProperty("oidcProviderName").GetString().ShouldBe("TestProvider");
    }

    [Fact, TestPriority(9)]
    public async Task OidcStart_WhenEnabled_ReturnsAuthorizationUrl()
    {
        var response = await _client.PostAsync("/api/auth/oidc/start", null);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var authUrl = body.GetProperty("authorizationUrl").GetString();
        authUrl.ShouldNotBeNullOrEmpty();
        authUrl.ShouldContain("authorize");
    }

    [Fact, TestPriority(10)]
    public async Task OidcCallback_ValidFlow_RedirectsWithOneTimeCode()
    {
        // Use the mock's valid state to simulate a successful callback
        var response = await _client.GetAsync(
            $"/api/auth/oidc/callback?code=valid-auth-code&state={MockOidcAuthService.ValidState}");

        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var location = response.Headers.Location?.ToString();
        location.ShouldNotBeNull();
        location.ShouldContain("/auth/oidc/callback");
        location.ShouldContain("code=");
        // Should NOT contain oidc_error
        location.ShouldNotContain("oidc_error");
    }

    [Fact, TestPriority(11)]
    public async Task OidcExchange_ValidOneTimeCode_ReturnsTokens()
    {
        // First, trigger a valid callback to get a one-time code
        var callbackResponse = await _client.GetAsync(
            $"/api/auth/oidc/callback?code=valid-auth-code&state={MockOidcAuthService.ValidState}");
        callbackResponse.StatusCode.ShouldBe(HttpStatusCode.Redirect);

        var location = callbackResponse.Headers.Location?.ToString();
        location.ShouldNotBeNull();

        // Extract the one-time code from the redirect URL
        var uri = new Uri("http://localhost" + location);
        var queryParams = System.Web.HttpUtility.ParseQueryString(uri.Query);
        var oneTimeCode = queryParams["code"];
        oneTimeCode.ShouldNotBeNullOrEmpty();

        // Exchange the one-time code for tokens
        var exchangeResponse = await _client.PostAsJsonAsync("/api/auth/oidc/exchange", new
        {
            code = oneTimeCode
        });

        exchangeResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        var body = await exchangeResponse.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("accessToken").GetString().ShouldNotBeNullOrEmpty();
        body.GetProperty("refreshToken").GetString().ShouldNotBeNullOrEmpty();
        body.GetProperty("expiresIn").GetInt32().ShouldBeGreaterThan(0);
    }

    [Fact, TestPriority(12)]
    public async Task OidcExchange_SameCodeTwice_SecondFails()
    {
        // First, trigger a valid callback
        var callbackResponse = await _client.GetAsync(
            $"/api/auth/oidc/callback?code=valid-auth-code&state={MockOidcAuthService.ValidState}");
        var location = callbackResponse.Headers.Location?.ToString()!;
        var uri = new Uri("http://localhost" + location);
        var queryParams = System.Web.HttpUtility.ParseQueryString(uri.Query);
        var oneTimeCode = queryParams["code"]!;

        // First exchange succeeds
        var response1 = await _client.PostAsJsonAsync("/api/auth/oidc/exchange", new { code = oneTimeCode });
        response1.StatusCode.ShouldBe(HttpStatusCode.OK);

        // Second exchange with same code fails
        var response2 = await _client.PostAsJsonAsync("/api/auth/oidc/exchange", new { code = oneTimeCode });
        response2.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact, TestPriority(13)]
    public async Task OidcExchange_InvalidCode_ReturnsNotFound()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/oidc/exchange", new
        {
            code = "completely-invalid-code"
        });

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact, TestPriority(14)]
    public async Task OidcCallback_UnauthorizedSubject_RedirectsWithError()
    {
        // Use the mock's state that returns a different subject
        var response = await _client.GetAsync(
            $"/api/auth/oidc/callback?code=valid-auth-code&state={MockOidcAuthService.WrongSubjectState}");

        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var location = response.Headers.Location?.ToString();
        location.ShouldNotBeNull();
        location.ShouldContain("oidc_error=unauthorized");
    }

    [Fact, TestPriority(15)]
    public async Task AuthStatus_IncludesOidcFields()
    {
        var response = await _client.GetAsync("/api/auth/status");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("setupCompleted").GetBoolean().ShouldBeTrue();
        body.GetProperty("oidcEnabled").GetBoolean().ShouldBeTrue();
        body.GetProperty("oidcProviderName").GetString().ShouldBe("TestProvider");
    }

    [Fact, TestPriority(16)]
    public async Task PasswordLogin_StillWorks_AfterOidcEnabled()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/login", new
        {
            username = "admin",
            password = "TestPassword123!"
        });

        // Should succeed (no 2FA since we skipped it in setup)
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        // No 2FA, so should have tokens directly
        body.GetProperty("requiresTwoFactor").GetBoolean().ShouldBeFalse();
    }

    [Fact, TestPriority(17)]
    public async Task OidcStatus_WhenSubjectCleared_StillEnabled()
    {
        // Clearing the authorized subject should NOT disable OIDC — it just means any user can log in
        await _factory.SetOidcAuthorizedSubjectAsync("");

        var response = await _client.GetAsync("/api/auth/status");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("oidcEnabled").GetBoolean().ShouldBeTrue();

        // Restore for subsequent tests
        await _factory.SetOidcAuthorizedSubjectAsync(MockOidcAuthService.AuthorizedSubject);
    }

    [Fact, TestPriority(17)]
    public async Task OidcStatus_WhenMissingIssuerUrl_ReturnsFalse()
    {
        // OIDC should be disabled when essential config (IssuerUrl) is missing
        await _factory.SetOidcIssuerUrlAsync("");

        var response = await _client.GetAsync("/api/auth/status");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("oidcEnabled").GetBoolean().ShouldBeFalse();

        // Restore for subsequent tests
        await _factory.SetOidcIssuerUrlAsync("https://mock-oidc-provider.test");
    }

    [Fact, TestPriority(17)]
    public async Task OidcCallback_WithoutLinkedSubject_AllowsAnyUser()
    {
        // Clear the authorized subject — any OIDC user should be allowed
        await _factory.SetOidcAuthorizedSubjectAsync("");

        // Use the "wrong subject" state — this returns a different subject than the authorized one
        // With no linked subject, it should still succeed
        var response = await _client.GetAsync(
            $"/api/auth/oidc/callback?code=valid-auth-code&state={MockOidcAuthService.WrongSubjectState}");

        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var location = response.Headers.Location?.ToString();
        location.ShouldNotBeNull();
        location.ShouldContain("code=");
        location.ShouldNotContain("oidc_error");

        // Restore for subsequent tests
        await _factory.SetOidcAuthorizedSubjectAsync(MockOidcAuthService.AuthorizedSubject);
    }

    [Fact, TestPriority(18)]
    public async Task OidcExchange_RandomCode_ReturnsNotFound()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/oidc/exchange", new
        {
            code = "completely-random-nonexistent-code"
        });

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    #region Exclusive Mode

    [Fact, TestPriority(19)]
    public async Task EnableExclusiveMode_AuthStatusReflectsIt()
    {
        await _factory.SetOidcExclusiveModeAsync(true);

        var response = await _client.GetAsync("/api/auth/status");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("oidcExclusiveMode").GetBoolean().ShouldBeTrue();
    }

    [Fact, TestPriority(20)]
    public async Task PasswordLogin_Blocked_WhenExclusiveModeActive()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/login", new
        {
            username = "admin",
            password = "TestPassword123!"
        });

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact, TestPriority(21)]
    public async Task TwoFactorLogin_Blocked_WhenExclusiveModeActive()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/login/2fa", new
        {
            loginToken = "some-token",
            code = "123456"
        });

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact, TestPriority(22)]
    public async Task PlexLoginPin_Blocked_WhenExclusiveModeActive()
    {
        var response = await _client.PostAsync("/api/auth/login/plex/pin", null);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact, TestPriority(23)]
    public async Task PlexLoginVerify_Blocked_WhenExclusiveModeActive()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/login/plex/verify", new
        {
            pinId = 12345
        });

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact, TestPriority(24)]
    public async Task OidcStart_StillWorks_WhenExclusiveModeActive()
    {
        var response = await _client.PostAsync("/api/auth/oidc/start", null);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("authorizationUrl").GetString().ShouldNotBeNullOrEmpty();
    }

    [Fact, TestPriority(25)]
    public async Task OidcCallback_StillWorks_WhenExclusiveModeActive()
    {
        var response = await _client.GetAsync(
            $"/api/auth/oidc/callback?code=valid-auth-code&state={MockOidcAuthService.ValidState}");

        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var location = response.Headers.Location?.ToString();
        location.ShouldNotBeNull();
        location.ShouldContain("code=");
        location.ShouldNotContain("oidc_error");
    }

    [Fact, TestPriority(26)]
    public async Task DisableExclusiveMode_PasswordLoginWorks_Again()
    {
        await _factory.SetOidcExclusiveModeAsync(false);

        var response = await _client.PostAsJsonAsync("/api/auth/login", new
        {
            username = "admin",
            password = "TestPassword123!"
        });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    #endregion

    #region Settings Changed During Callback

    [Fact, TestPriority(27)]
    public async Task OidcCallback_WhenIssuerUrlChangesDuringCallback_RedirectsUnauthorized()
    {
        _factory.SetDuringCallback(() => _factory.SetOidcIssuerUrlAsync("https://changed-oidc-provider.test"));
        try
        {
            var response = await _client.GetAsync(
                $"/api/auth/oidc/callback?code=valid-auth-code&state={MockOidcAuthService.ValidState}");

            response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
            var location = response.Headers.Location?.ToString();
            location.ShouldNotBeNull();
            location.ShouldContain("oidc_error=unauthorized");
            location.ShouldNotContain("code=");
        }
        finally
        {
            _factory.SetDuringCallback(null);
            await _factory.SetOidcIssuerUrlAsync("https://mock-oidc-provider.test");
        }
    }

    [Fact, TestPriority(28)]
    public async Task OidcCallback_WhenClientIdChangesDuringCallback_RedirectsUnauthorized()
    {
        _factory.SetDuringCallback(() => _factory.SetOidcClientIdAsync("changed-client"));
        try
        {
            var response = await _client.GetAsync(
                $"/api/auth/oidc/callback?code=valid-auth-code&state={MockOidcAuthService.ValidState}");

            response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
            var location = response.Headers.Location?.ToString();
            location.ShouldNotBeNull();
            location.ShouldContain("oidc_error=unauthorized");
            location.ShouldNotContain("code=");
        }
        finally
        {
            _factory.SetDuringCallback(null);
            await _factory.SetOidcClientIdAsync("test-client");
        }
    }

    [Fact, TestPriority(29)]
    public async Task OidcCallback_WhenProviderNameChangesDuringCallback_StillLogsIn()
    {
        _factory.SetDuringCallback(() => _factory.SetOidcProviderNameAsync("ChangedProvider"));
        try
        {
            var response = await _client.GetAsync(
                $"/api/auth/oidc/callback?code=valid-auth-code&state={MockOidcAuthService.ValidState}");

            response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
            var location = response.Headers.Location?.ToString();
            location.ShouldNotBeNull();
            location.ShouldContain("/auth/oidc/callback");
            location.ShouldContain("code=");
            location.ShouldNotContain("oidc_error");
        }
        finally
        {
            _factory.SetDuringCallback(null);
            await _factory.SetOidcProviderNameAsync("TestProvider");
        }
    }

    [Fact, TestPriority(30)]
    public async Task OidcCallback_WhenOidcDisabledDuringCallback_RedirectsUnauthorized()
    {
        int refreshTokensBefore = await _factory.CountRefreshTokensAsync();
        int storedCodesBefore = _factory.MockOidc.StoreOneTimeCodeCallCount;
        int callbacksBefore = _factory.MockOidc.HandleCallbackCallCount;
        _factory.SetDuringCallback(() => _factory.SetOidcEnabledAsync(false));
        try
        {
            var response = await _client.GetAsync(
                $"/api/auth/oidc/callback?code=valid-auth-code&state={MockOidcAuthService.ValidState}");

            response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
            var location = response.Headers.Location?.ToString();
            location.ShouldNotBeNull();
            location.ShouldContain("oidc_error=unauthorized");
            location.ShouldNotContain("code=");
            _factory.MockOidc.HandleCallbackCallCount.ShouldBe(callbacksBefore + 1);
            _factory.MockOidc.StoreOneTimeCodeCallCount.ShouldBe(storedCodesBefore);
            (await _factory.CountRefreshTokensAsync()).ShouldBe(refreshTokensBefore);
        }
        finally
        {
            _factory.SetDuringCallback(null);
            await _factory.SetOidcEnabledAsync(true);
        }
    }

    [Fact, TestPriority(31)]
    public async Task OidcCallback_WhenOidcDisabledBeforeCallback_RedirectsUnauthorizedWithoutContactingProvider()
    {
        int refreshTokensBefore = await _factory.CountRefreshTokensAsync();
        int storedCodesBefore = _factory.MockOidc.StoreOneTimeCodeCallCount;
        int callbacksBefore = _factory.MockOidc.HandleCallbackCallCount;
        await _factory.SetOidcEnabledAsync(false);
        try
        {
            var response = await _client.GetAsync(
                $"/api/auth/oidc/callback?code=valid-auth-code&state={MockOidcAuthService.ValidState}");

            response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
            var location = response.Headers.Location?.ToString();
            location.ShouldNotBeNull();
            location.ShouldContain("oidc_error=unauthorized");
            location.ShouldNotContain("code=");
            _factory.MockOidc.HandleCallbackCallCount.ShouldBe(callbacksBefore);
            _factory.MockOidc.StoreOneTimeCodeCallCount.ShouldBe(storedCodesBefore);
            (await _factory.CountRefreshTokensAsync()).ShouldBe(refreshTokensBefore);
        }
        finally
        {
            await _factory.SetOidcEnabledAsync(true);
        }
    }

    #endregion

    #region Test Infrastructure

    /// <summary>
    /// Custom factory that replaces IOidcAuthService with a mock for testing.
    /// </summary>
    public class OidcWebApplicationFactory : WebApplicationFactory<Program>
    {
        private readonly string _tempDir;

        public OidcWebApplicationFactory()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), $"cleanuparr-oidc-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_tempDir);

            // Redirect all database contexts to this factory's temp directory.
            ConfigurationPathProvider.SetConfigPath(_tempDir);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");

            builder.ConfigureServices(services =>
            {
                // Replace IOidcAuthService with mock
                var oidcDescriptor = services.SingleOrDefault(d => d.ServiceType == typeof(IOidcAuthService));
                if (oidcDescriptor != null) services.Remove(oidcDescriptor);

                services.AddSingleton<IOidcAuthService, MockOidcAuthService>();

                // Remove all hosted services (Quartz scheduler, BackgroundJobManager) to prevent
                // Quartz.Logging.LogProvider.ResolvedLogProvider (a cached Lazy<T>) from being accessed
                // with a disposed ILoggerFactory from the previous factory lifecycle.
                // Auth tests don't depend on background job scheduling, so this is safe.
                foreach (var hostedService in services.Where(d => d.ServiceType == typeof(IHostedService)).ToList())
                    services.Remove(hostedService);
            });
        }

        /// <summary>
        /// Enables OIDC on the user in the UsersContext database.
        /// </summary>
        public async Task EnableOidcAsync()
        {
            using var scope = Services.CreateScope();
            var usersContext = scope.ServiceProvider.GetRequiredService<UsersContext>();

            var user = await usersContext.Users.FirstOrDefaultAsync();
            if (user is null)
            {
                return;
            }

            user.Oidc = new OidcConfig
            {
                Enabled = true,
                IssuerUrl = "https://mock-oidc-provider.test",
                ClientId = "test-client",
                ClientSecret = "test-secret",
                Scopes = "openid profile email",
                AuthorizedSubject = MockOidcAuthService.AuthorizedSubject,
                ProviderName = "TestProvider"
            };

            await usersContext.SaveChangesAsync();
        }

        public async Task SetOidcIssuerUrlAsync(string issuerUrl)
        {
            using var scope = Services.CreateScope();
            var usersContext = scope.ServiceProvider.GetRequiredService<UsersContext>();

            var user = await usersContext.Users.FirstOrDefaultAsync();
            if (user is not null)
            {
                user.Oidc.IssuerUrl = issuerUrl;
                await usersContext.SaveChangesAsync();
            }
        }

        public async Task SetOidcEnabledAsync(bool enabled)
        {
            using var scope = Services.CreateScope();
            var usersContext = scope.ServiceProvider.GetRequiredService<UsersContext>();

            var user = await usersContext.Users.FirstOrDefaultAsync();
            if (user is not null)
            {
                user.Oidc.Enabled = enabled;
                await usersContext.SaveChangesAsync();
            }
        }

        public async Task<int> CountRefreshTokensAsync()
        {
            using var scope = Services.CreateScope();
            var usersContext = scope.ServiceProvider.GetRequiredService<UsersContext>();
            return await usersContext.RefreshTokens.CountAsync();
        }

        public MockOidcAuthService MockOidc => (MockOidcAuthService)Services.GetRequiredService<IOidcAuthService>();

        public async Task SetOidcClientIdAsync(string clientId)
        {
            using var scope = Services.CreateScope();
            var usersContext = scope.ServiceProvider.GetRequiredService<UsersContext>();

            var user = await usersContext.Users.FirstOrDefaultAsync();
            if (user is not null)
            {
                user.Oidc.ClientId = clientId;
                await usersContext.SaveChangesAsync();
            }
        }

        public async Task SetOidcProviderNameAsync(string providerName)
        {
            using var scope = Services.CreateScope();
            var usersContext = scope.ServiceProvider.GetRequiredService<UsersContext>();

            var user = await usersContext.Users.FirstOrDefaultAsync();
            if (user is not null)
            {
                user.Oidc.ProviderName = providerName;
                await usersContext.SaveChangesAsync();
            }
        }

        public void SetDuringCallback(Func<Task>? action)
        {
            ((MockOidcAuthService)Services.GetRequiredService<IOidcAuthService>()).DuringCallback = action;
        }

        public async Task SetOidcAuthorizedSubjectAsync(string subject)
        {
            using var scope = Services.CreateScope();
            var usersContext = scope.ServiceProvider.GetRequiredService<UsersContext>();

            var user = await usersContext.Users.FirstOrDefaultAsync();
            if (user is not null)
            {
                user.Oidc.AuthorizedSubject = subject;
                await usersContext.SaveChangesAsync();
            }
        }

        public async Task SetOidcExclusiveModeAsync(bool enabled)
        {
            using var scope = Services.CreateScope();
            var usersContext = scope.ServiceProvider.GetRequiredService<UsersContext>();

            var user = await usersContext.Users.FirstOrDefaultAsync();
            if (user is not null)
            {
                user.Oidc.ExclusiveMode = enabled;
                await usersContext.SaveChangesAsync();
            }
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);

            if (disposing && Directory.Exists(_tempDir))
            {
                try { Directory.Delete(_tempDir, true); } catch { /* best effort */ }
            }
        }
    }

    /// <summary>
    /// Mock OIDC auth service that simulates IdP behavior without network calls.
    /// </summary>
    public sealed class MockOidcAuthService : IOidcAuthService
    {
        public const string ValidState = "mock-valid-state";
        public const string WrongSubjectState = "mock-wrong-subject-state";
        public const string AuthorizedSubject = "mock-authorized-subject-123";

        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, OidcTokenExchangeResult> _oneTimeCodes = new();

        public Func<Task>? DuringCallback { get; set; }

        public int HandleCallbackCallCount { get; private set; }

        public int StoreOneTimeCodeCallCount { get; private set; }

        public Task<OidcAuthorizationResult> StartAuthorization(string redirectUri, string? initiatorUserId = null)
        {
            return Task.FromResult(new OidcAuthorizationResult
            {
                AuthorizationUrl = $"https://mock-oidc-provider.test/authorize?redirect_uri={Uri.EscapeDataString(redirectUri)}&state={ValidState}",
                State = ValidState
            });
        }

        public async Task<OidcCallbackResult> HandleCallback(string code, string state, string redirectUri)
        {
            HandleCallbackCallCount++;
            if (DuringCallback is not null)
            {
                await DuringCallback();
            }

            if (state == ValidState)
            {
                return new OidcCallbackResult
                {
                    Success = true,
                    Subject = AuthorizedSubject,
                    PreferredUsername = "testuser",
                    Email = "testuser@example.com"
                };
            }

            if (state == WrongSubjectState)
            {
                return new OidcCallbackResult
                {
                    Success = true,
                    Subject = "wrong-subject-that-doesnt-match",
                    PreferredUsername = "wronguser",
                    Email = "wrong@example.com"
                };
            }

            return new OidcCallbackResult
            {
                Success = false,
                Error = "Invalid or expired OIDC state"
            };
        }

        public string StoreOneTimeCode(string accessToken, string refreshToken, int expiresIn)
        {
            StoreOneTimeCodeCallCount++;
            var code = Guid.NewGuid().ToString("N");
            _oneTimeCodes.TryAdd(code, new OidcTokenExchangeResult
            {
                AccessToken = accessToken,
                RefreshToken = refreshToken,
                ExpiresIn = expiresIn
            });
            return code;
        }

        public OidcTokenExchangeResult? ExchangeOneTimeCode(string code)
        {
            return _oneTimeCodes.TryRemove(code, out var result) ? result : null;
        }
    }

    #endregion
}
