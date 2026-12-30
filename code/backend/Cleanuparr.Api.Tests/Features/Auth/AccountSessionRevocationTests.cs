using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Cleanuparr.Api.Tests.Features.Auth;

[Collection("Auth Integration Tests")]
public sealed class AccountSessionRevocationTests : IClassFixture<CustomWebApplicationFactory>
{
    private const string Username = "sessionadmin";
    private const string Password = "SessionPassword123!";

    private readonly CustomWebApplicationFactory _factory;

    public AccountSessionRevocationTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RefreshToken_AfterEnablingTwoFactor_IsRevoked()
    {
        (HttpClient client, string refreshToken) = await SetupAndLoginAsync();

        try
        {
            await EnableTwoFactorAsync(client);

            HttpResponseMessage refresh = await _factory.CreateClient().PostAsJsonAsync("/api/auth/refresh", new { refreshToken });

            refresh.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }
        finally
        {
            await ResetTwoFactorAsync();
        }
    }

    [Fact]
    public async Task RefreshToken_AfterRegeneratingTwoFactor_IsRevoked()
    {
        (HttpClient client, string _) = await SetupAndLoginAsync();

        try
        {
            (string secret, string recoveryCode) = await EnableTwoFactorAsync(client);

            HttpResponseMessage login = await _factory.CreateClient().PostAsJsonAsync("/api/auth/login", new
            {
                username = Username,
                password = Password
            });
            login.StatusCode.ShouldBe(HttpStatusCode.OK);
            string loginToken = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("loginToken").GetString()!;

            HttpResponseMessage verify = await _factory.CreateClient().PostAsJsonAsync("/api/auth/login/2fa", new
            {
                loginToken,
                code = TotpTestHelper.GenerateTotpCode(secret)
            });
            verify.StatusCode.ShouldBe(HttpStatusCode.OK);
            string refreshToken = (await verify.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("refreshToken").GetString()!;

            HttpResponseMessage regenerate = await client.PostAsJsonAsync("/api/account/2fa/regenerate", new
            {
                password = Password,
                totpCode = recoveryCode
            });
            regenerate.StatusCode.ShouldBe(HttpStatusCode.OK);

            HttpResponseMessage refresh = await _factory.CreateClient().PostAsJsonAsync("/api/auth/refresh", new { refreshToken });

            refresh.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }
        finally
        {
            await ResetTwoFactorAsync();
        }
    }

    [Fact]
    public async Task Control_EnablingTwoFactorSetup_KeepsRefreshToken()
    {
        (HttpClient client, string refreshToken) = await SetupAndLoginAsync();

        try
        {
            HttpResponseMessage enable = await client.PostAsJsonAsync("/api/account/2fa/enable", new { password = Password });
            enable.StatusCode.ShouldBe(HttpStatusCode.OK);

            HttpResponseMessage refresh = await _factory.CreateClient().PostAsJsonAsync("/api/auth/refresh", new { refreshToken });

            refresh.StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        finally
        {
            await ResetTwoFactorAsync();
        }
    }

    [Fact]
    public async Task RefreshToken_AfterUnlinkingPlex_IsRevoked()
    {
        (HttpClient client, string refreshToken) = await SetupAndLoginAsync();
        await SetPlexLinkAsync();

        HttpResponseMessage unlink = await client.DeleteAsync("/api/account/plex/link");
        unlink.StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage refresh = await _factory.CreateClient().PostAsJsonAsync("/api/auth/refresh", new { refreshToken });

        refresh.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task RefreshToken_AfterUnlinkingOidc_IsRevoked()
    {
        (HttpClient client, string refreshToken) = await SetupAndLoginAsync();
        await SetOidcAsync();

        HttpResponseMessage unlink = await client.DeleteAsync("/api/account/oidc/link");
        unlink.StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage refresh = await _factory.CreateClient().PostAsJsonAsync("/api/auth/refresh", new { refreshToken });

        refresh.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task RefreshToken_AfterDisablingOidc_IsRevoked()
    {
        (HttpClient client, string refreshToken) = await SetupAndLoginAsync();
        await SetOidcAsync();

        HttpResponseMessage update = await client.PutAsJsonAsync("/api/account/oidc", new
        {
            enabled = false,
            issuerUrl = "https://oidc.test",
            clientId = "client",
            clientSecret = "",
            scopes = "openid profile email",
            providerName = "OIDC",
            redirectUrl = "",
            exclusiveMode = false
        });
        update.StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage refresh = await _factory.CreateClient().PostAsJsonAsync("/api/auth/refresh", new { refreshToken });

        refresh.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Control_OidcSaveLeavingEnabled_KeepsRefreshToken()
    {
        (HttpClient client, string refreshToken) = await SetupAndLoginAsync();
        await SetOidcAsync();

        HttpResponseMessage update = await client.PutAsJsonAsync("/api/account/oidc", new
        {
            enabled = true,
            issuerUrl = "https://oidc.test",
            clientId = "client",
            clientSecret = "secret",
            scopes = "openid profile email",
            providerName = "OIDC",
            redirectUrl = "",
            exclusiveMode = false
        });
        update.StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage refresh = await _factory.CreateClient().PostAsJsonAsync("/api/auth/refresh", new { refreshToken });

        refresh.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Control_OidcSaveLeavingDisabled_KeepsRefreshToken()
    {
        (HttpClient client, string refreshToken) = await SetupAndLoginAsync();

        HttpResponseMessage update = await client.PutAsJsonAsync("/api/account/oidc", new
        {
            enabled = false,
            issuerUrl = "https://oidc.test",
            clientId = "client",
            clientSecret = "secret",
            scopes = "openid profile email",
            providerName = "OIDC",
            redirectUrl = "",
            exclusiveMode = false
        });
        update.StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage refresh = await _factory.CreateClient().PostAsJsonAsync("/api/auth/refresh", new { refreshToken });

        refresh.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private async Task<(HttpClient Client, string RefreshToken)> SetupAndLoginAsync()
    {
        HttpClient client = _factory.CreateClient();

        if (await HasUserAsync())
        {
            await ResetAccountFlagsAsync();
        }
        else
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

        JsonElement tokens = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tokens");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GetProperty("accessToken").GetString());
        client.AddCurrentPassword(Password);

        return (client, tokens.GetProperty("refreshToken").GetString()!);
    }

    private async Task<(string Secret, string RecoveryCode)> EnableTwoFactorAsync(HttpClient client)
    {
        HttpResponseMessage enable = await client.PostAsJsonAsync("/api/account/2fa/enable", new { password = Password });
        enable.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonElement setup = await enable.Content.ReadFromJsonAsync<JsonElement>();
        string secret = setup.GetProperty("secret").GetString()!;
        string recoveryCode = setup.GetProperty("recoveryCodes")[0].GetString()!;

        HttpResponseMessage verify = await client.PostAsJsonAsync("/api/account/2fa/enable/verify", new
        {
            code = TotpTestHelper.GenerateTotpCode(secret)
        });
        verify.StatusCode.ShouldBe(HttpStatusCode.OK);

        return (secret, recoveryCode);
    }

    private async Task<bool> HasUserAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        UsersContext context = scope.ServiceProvider.GetRequiredService<UsersContext>();
        return await context.Users.AnyAsync();
    }

    private async Task ResetAccountFlagsAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        UsersContext context = scope.ServiceProvider.GetRequiredService<UsersContext>();
        User user = await context.Users.FirstAsync();
        user.TotpEnabled = false;
        user.TotpSecret = string.Empty;
        user.PlexAccountId = null;
        user.PlexUsername = null;
        user.PlexEmail = null;
        user.PlexAuthToken = null;
        user.Oidc = new OidcConfig();
        await context.SaveChangesAsync();
    }

    private async Task ResetTwoFactorAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        UsersContext context = scope.ServiceProvider.GetRequiredService<UsersContext>();
        User user = await context.Users.FirstAsync();
        user.TotpEnabled = false;
        user.TotpSecret = string.Empty;
        await context.SaveChangesAsync();
    }

    private async Task SetPlexLinkAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        UsersContext context = scope.ServiceProvider.GetRequiredService<UsersContext>();
        User user = await context.Users.FirstAsync();
        user.PlexAccountId = "42";
        user.PlexUsername = "plexuser";
        user.PlexEmail = "plex@example.com";
        user.PlexAuthToken = "plex-token";
        await context.SaveChangesAsync();
    }

    private async Task SetOidcAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        UsersContext context = scope.ServiceProvider.GetRequiredService<UsersContext>();
        User user = await context.Users.FirstAsync();
        user.Oidc = new OidcConfig
        {
            Enabled = true,
            IssuerUrl = "https://oidc.test",
            ClientId = "client",
            ClientSecret = "secret",
            Scopes = "openid profile email",
            AuthorizedSubject = "subject-123",
            ProviderName = "OIDC"
        };
        await context.SaveChangesAsync();
    }
}
