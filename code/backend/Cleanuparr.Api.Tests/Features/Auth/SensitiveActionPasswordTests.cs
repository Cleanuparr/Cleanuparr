using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cleanuparr.Api.Features.Auth;
using Cleanuparr.Infrastructure.Features.Auth;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Auth;
using Cleanuparr.Persistence.Models.Configuration.General;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Shouldly;

namespace Cleanuparr.Api.Tests.Features.Auth;

[Collection("Auth Integration Tests")]
public class SensitiveActionPasswordTests : IClassFixture<SensitiveActionPasswordTests.SensitiveActionFactory>, IAsyncLifetime
{
    private const string Username = "sensitiveadmin";
    private const string Password = "SensitivePassword123!";
    private const string NonAsciiPassword = "Pässwördé密123!";
    private const string SpacePassword = "Space Password123!";
    private const string ApiKey = "0123456789abcdef0123456789abcdef";

    private static readonly string PasswordHash = new PasswordService().HashPassword(Password);
    private static readonly string NonAsciiPasswordHash = new PasswordService().HashPassword(NonAsciiPassword);
    private static readonly string SpacePasswordHash = new PasswordService().HashPassword(SpacePassword);

    private readonly SensitiveActionFactory _factory;
    private readonly HttpClient _client;

    public SensitiveActionPasswordTests(SensitiveActionFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    public async Task InitializeAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();

        DataContext dataContext = scope.ServiceProvider.GetRequiredService<DataContext>();
        GeneralConfig config = await dataContext.GeneralConfigs.FirstAsync();
        config.Auth.DisableAuthForLocalAddresses = true;
        config.Auth.TrustForwardedHeaders = false;
        config.Auth.TrustedNetworks = [];
        await dataContext.SaveChangesAsync();

        UsersContext usersContext = scope.ServiceProvider.GetRequiredService<UsersContext>();
        User? user = await usersContext.Users.FirstOrDefaultAsync();
        if (user is null)
        {
            user = new User
            {
                Id = Guid.NewGuid(),
                Username = Username,
                PasswordHash = PasswordHash,
                TotpSecret = string.Empty,
                TotpEnabled = false,
                ApiKey = ApiKey,
                SetupCompleted = true,
                CreatedAt = _factory.Clock.GetUtcNow(),
                UpdatedAt = _factory.Clock.GetUtcNow()
            };
            usersContext.Users.Add(user);
        }
        else
        {
            user.Username = Username;
            user.PasswordHash = PasswordHash;
            user.TotpSecret = string.Empty;
            user.TotpEnabled = false;
            user.ApiKey = ApiKey;
            user.SetupCompleted = true;
            user.FailedLoginAttempts = 0;
            user.LockoutEnd = null;
            user.PlexAccountId = null;
            user.PlexUsername = null;
            user.PlexEmail = null;
            user.PlexAuthToken = null;
        }

        user.Oidc = new OidcConfig
        {
            Enabled = true,
            IssuerUrl = "https://auth.example.com/",
            ClientId = "cleanuparr",
            ProviderName = "OIDC"
        };

        usersContext.RecoveryCodes.RemoveRange(usersContext.RecoveryCodes);
        await usersContext.SaveChangesAsync();

        _factory.PlexAuthService.RequestPin(Arg.Any<string?>())
            .Returns(new PlexPinResult { PinId = 1, PinCode = "123456", AuthUrl = "https://plex.tv/link" });
        _factory.PlexAuthService.CheckPin(Arg.Any<int>())
            .Returns(new PlexPinCheckResult { Completed = false });
        _factory.OidcAuthService.StartAuthorization(Arg.Any<string>(), Arg.Any<string?>())
            .Returns(new OidcAuthorizationResult { AuthorizationUrl = "https://auth.example.com/authorize", State = "state" });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData("get-api-key")]
    [InlineData("regenerate-api-key")]
    [InlineData("plex-link")]
    [InlineData("plex-link-verify")]
    [InlineData("update-oidc")]
    [InlineData("oidc-link")]
    [InlineData("plex-unlink")]
    [InlineData("oidc-unlink")]
    public async Task WithoutPassword_IsRefused(string action)
    {
        using HttpResponseMessage response = await _client.SendAsync(BuildRequest(action));

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("code").GetString().ShouldBe(CurrentPasswordService.PasswordRequiredCode);
    }

    [Theory]
    [InlineData("get-api-key")]
    [InlineData("regenerate-api-key")]
    [InlineData("plex-link")]
    [InlineData("plex-link-verify")]
    [InlineData("update-oidc")]
    [InlineData("oidc-link")]
    [InlineData("plex-unlink")]
    [InlineData("oidc-unlink")]
    public async Task WithWrongPassword_IsRefusedAsInvalidPassword(string action)
    {
        HttpRequestMessage request = BuildRequest(action);
        request.Headers.TryAddWithoutValidation(CurrentPasswordService.HeaderName, "wrong-password");

        using HttpResponseMessage response = await _client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("code").GetString().ShouldBe(CurrentPasswordService.PasswordRequiredCode);
        body.GetProperty("detail").GetString().ShouldBe("Invalid password");
        body.GetProperty("retryAfterSeconds").GetInt32().ShouldBeGreaterThan(0);
    }

    [Theory]
    [InlineData("get-api-key")]
    [InlineData("regenerate-api-key")]
    [InlineData("plex-link")]
    [InlineData("plex-link-verify")]
    [InlineData("update-oidc")]
    [InlineData("oidc-link")]
    [InlineData("plex-unlink")]
    [InlineData("oidc-unlink")]
    public async Task WithRightPassword_Succeeds(string action)
    {
        HttpRequestMessage request = BuildRequest(action);
        request.Headers.TryAddWithoutValidation(CurrentPasswordService.HeaderName, Uri.EscapeDataString(Password));

        using HttpResponseMessage response = await _client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("get-api-key")]
    [InlineData("regenerate-api-key")]
    [InlineData("plex-link")]
    [InlineData("plex-link-verify")]
    [InlineData("update-oidc")]
    [InlineData("oidc-link")]
    [InlineData("plex-unlink")]
    [InlineData("oidc-unlink")]
    public async Task WithNonAsciiPassword_Succeeds(string action)
    {
        await SetPasswordHashAsync(NonAsciiPasswordHash);
        HttpRequestMessage request = BuildRequest(action);
        request.Headers.TryAddWithoutValidation(
            CurrentPasswordService.HeaderName, Uri.EscapeDataString(NonAsciiPassword));

        using HttpResponseMessage response = await _client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task WithSpacePasswordSentAsPercentTwenty_Succeeds()
    {
        await SetPasswordHashAsync(SpacePasswordHash);
        HttpRequestMessage request = BuildRequest("get-api-key");
        request.Headers.TryAddWithoutValidation(
            CurrentPasswordService.HeaderName, "Space%20Password123!");

        using HttpResponseMessage response = await _client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("get-api-key")]
    [InlineData("regenerate-api-key")]
    [InlineData("plex-link")]
    [InlineData("plex-link-verify")]
    [InlineData("update-oidc")]
    [InlineData("oidc-link")]
    [InlineData("plex-unlink")]
    [InlineData("oidc-unlink")]
    public async Task WithJwt_WithoutPassword_IsRefused(string action)
    {
        HttpRequestMessage request = BuildRequest(action);
        await AddJwtAsync(request);

        using HttpResponseMessage response = await _client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("code").GetString().ShouldBe(CurrentPasswordService.PasswordRequiredCode);
    }

    [Theory]
    [InlineData("get-api-key")]
    [InlineData("regenerate-api-key")]
    [InlineData("plex-link")]
    [InlineData("plex-link-verify")]
    [InlineData("update-oidc")]
    [InlineData("oidc-link")]
    [InlineData("plex-unlink")]
    [InlineData("oidc-unlink")]
    public async Task WithJwt_WithRightPassword_Succeeds(string action)
    {
        HttpRequestMessage request = BuildRequest(action);
        await AddJwtAsync(request);
        request.Headers.TryAddWithoutValidation(
            CurrentPasswordService.HeaderName, Uri.EscapeDataString(Password));

        using HttpResponseMessage response = await _client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("get-api-key")]
    [InlineData("regenerate-api-key")]
    [InlineData("plex-link")]
    [InlineData("plex-link-verify")]
    [InlineData("update-oidc")]
    [InlineData("oidc-link")]
    [InlineData("plex-unlink")]
    [InlineData("oidc-unlink")]
    public async Task WithApiKey_WithoutPassword_IsRefused(string action)
    {
        HttpRequestMessage request = BuildRequest(action);
        request.Headers.Add("X-Api-Key", ApiKey);

        using HttpResponseMessage response = await _client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("code").GetString().ShouldBe(CurrentPasswordService.PasswordRequiredCode);
    }

    [Theory]
    [InlineData("get-api-key")]
    [InlineData("regenerate-api-key")]
    [InlineData("plex-link")]
    [InlineData("plex-link-verify")]
    [InlineData("update-oidc")]
    [InlineData("oidc-link")]
    [InlineData("plex-unlink")]
    [InlineData("oidc-unlink")]
    public async Task WithApiKey_WithRightPassword_Succeeds(string action)
    {
        HttpRequestMessage request = BuildRequest(action);
        request.Headers.Add("X-Api-Key", ApiKey);
        request.Headers.TryAddWithoutValidation(
            CurrentPasswordService.HeaderName, Uri.EscapeDataString(Password));

        using HttpResponseMessage response = await _client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task WrongPasswords_AreCountedAndLockedOutUntilTheyExpire()
    {
        HttpRequestMessage first = BuildRequest("get-api-key");
        first.Headers.TryAddWithoutValidation(CurrentPasswordService.HeaderName, "wrong-one");
        using HttpResponseMessage firstResponse = await _client.SendAsync(first);
        firstResponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        User lockedUser = await GetUserAsync();
        lockedUser.FailedLoginAttempts.ShouldBe(1);
        lockedUser.LockoutEnd.ShouldNotBeNull();

        HttpRequestMessage locked = BuildRequest("get-api-key");
        locked.Headers.TryAddWithoutValidation(
            CurrentPasswordService.HeaderName, Uri.EscapeDataString(Password));
        using HttpResponseMessage lockedResponse = await _client.SendAsync(locked);
        lockedResponse.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        JsonElement lockedBody = await lockedResponse.Content.ReadFromJsonAsync<JsonElement>();
        lockedBody.GetProperty("detail").GetString().ShouldBe("Account is locked");
        lockedBody.GetProperty("retryAfterSeconds").GetInt32().ShouldBeGreaterThan(0);

        _factory.Clock.Advance(TimeSpan.FromSeconds(3));

        HttpRequestMessage second = BuildRequest("get-api-key");
        second.Headers.TryAddWithoutValidation(CurrentPasswordService.HeaderName, "wrong-two");
        using HttpResponseMessage secondResponse = await _client.SendAsync(second);
        secondResponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        JsonElement secondBody = await secondResponse.Content.ReadFromJsonAsync<JsonElement>();
        secondBody.GetProperty("retryAfterSeconds").GetInt32().ShouldBeGreaterThan(2);
        (await GetUserAsync()).FailedLoginAttempts.ShouldBe(2);

        _factory.Clock.Advance(TimeSpan.FromSeconds(5));

        HttpRequestMessage correct = BuildRequest("get-api-key");
        correct.Headers.TryAddWithoutValidation(
            CurrentPasswordService.HeaderName, Uri.EscapeDataString(Password));
        using HttpResponseMessage correctResponse = await _client.SendAsync(correct);
        correctResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        User resetUser = await GetUserAsync();
        resetUser.FailedLoginAttempts.ShouldBe(0);
        resetUser.LockoutEnd.ShouldBeNull();
    }

    [Fact]
    public async Task PasswordConfirmation_ResetsFailuresWithoutTwoFactor()
    {
        await SetTotpAsync(enabled: false, secret: string.Empty);
        await AttemptWrongCurrentPasswordAsync();
        (await GetUserAsync()).FailedLoginAttempts.ShouldBe(1);

        _factory.Clock.Advance(TimeSpan.FromSeconds(3));
        await ConfirmPasswordAsync();

        User user = await GetUserAsync();
        user.FailedLoginAttempts.ShouldBe(0);
        user.LockoutEnd.ShouldBeNull();
    }

    [Fact]
    public async Task PasswordConfirmation_KeepsFailuresWithTwoFactor()
    {
        await SetTotpAsync(enabled: true, secret: "JBSWY3DPEHPK3PXP");
        await AttemptWrongCurrentPasswordAsync();
        User afterFailure = await GetUserAsync();
        afterFailure.FailedLoginAttempts.ShouldBe(1);
        DateTimeOffset lockoutEnd = afterFailure.LockoutEnd!.Value;

        _factory.Clock.Advance(TimeSpan.FromSeconds(3));
        await ConfirmPasswordAsync();

        User user = await GetUserAsync();
        user.FailedLoginAttempts.ShouldBe(1);
        user.LockoutEnd.ShouldBe(lockoutEnd);
    }

    [Fact]
    public async Task WrongTwoFactorCodes_KeepGrowingAcrossPasswordConfirmations()
    {
        await SetTotpAsync(enabled: true, secret: "JBSWY3DPEHPK3PXP");

        int firstWait = await SubmitWrongTwoFactorCodeAsync();
        firstWait.ShouldBe(2);
        (await GetUserAsync()).FailedLoginAttempts.ShouldBe(1);

        _factory.Clock.Advance(TimeSpan.FromSeconds(3));
        await ConfirmPasswordAsync();
        (await GetUserAsync()).FailedLoginAttempts.ShouldBe(1);

        _factory.Clock.Advance(TimeSpan.FromSeconds(3));
        int secondWait = await SubmitWrongTwoFactorCodeAsync();
        secondWait.ShouldBe(4);
        (await GetUserAsync()).FailedLoginAttempts.ShouldBe(2);

        _factory.Clock.Advance(TimeSpan.FromSeconds(5));
        await ConfirmPasswordAsync();
        (await GetUserAsync()).FailedLoginAttempts.ShouldBe(2);

        _factory.Clock.Advance(TimeSpan.FromSeconds(5));
        int thirdWait = await SubmitWrongTwoFactorCodeAsync();
        thirdWait.ShouldBe(6);
        (await GetUserAsync()).FailedLoginAttempts.ShouldBe(3);
    }

    [Fact]
    public async Task WrongPasswordsOnBodyActions_CountForEachOther()
    {
        using (HttpResponseMessage passwordResponse = await ChangePasswordAsync("wrong-password", "NewPassword123!"))
        {
            passwordResponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            JsonElement body = await passwordResponse.Content.ReadFromJsonAsync<JsonElement>();
            body.GetProperty("detail").GetString().ShouldBe("Current password is incorrect");
            body.GetProperty("retryAfterSeconds").GetInt32().ShouldBe(2);
        }

        (await GetUserAsync()).FailedLoginAttempts.ShouldBe(1);
        _factory.Clock.Advance(TimeSpan.FromSeconds(3));

        using (HttpResponseMessage enableResponse = await StartEnable2faAsync("wrong-password"))
        {
            enableResponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            JsonElement body = await enableResponse.Content.ReadFromJsonAsync<JsonElement>();
            body.GetProperty("detail").GetString().ShouldBe("Incorrect password");
            body.GetProperty("retryAfterSeconds").GetInt32().ShouldBe(4);
        }

        (await GetUserAsync()).FailedLoginAttempts.ShouldBe(2);
        _factory.Clock.Advance(TimeSpan.FromSeconds(5));

        using (HttpResponseMessage usernameResponse = await ChangeUsernameAsync("wrong-password", "renamedadmin"))
        {
            usernameResponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            JsonElement body = await usernameResponse.Content.ReadFromJsonAsync<JsonElement>();
            body.GetProperty("detail").GetString().ShouldBe("Current password is incorrect");
            body.GetProperty("retryAfterSeconds").GetInt32().ShouldBe(6);
        }

        User user = await GetUserAsync();
        user.FailedLoginAttempts.ShouldBe(3);
        user.Username.ShouldBe(Username);
    }

    [Fact]
    public async Task LockedOutActions_WithRightPassword_AreRefusedAndChangeNothing()
    {
        User before = await GetUserAsync();

        using (HttpResponseMessage wrong = await ChangePasswordAsync("wrong-password", "NewPassword123!"))
        {
            wrong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        User locked = await GetUserAsync();
        locked.FailedLoginAttempts.ShouldBe(1);
        DateTimeOffset lockoutEnd = locked.LockoutEnd!.Value;

        foreach (HttpResponseMessage response in new[]
                 {
                     await ChangePasswordAsync(Password, "NewPassword123!"),
                     await ChangeUsernameAsync(Password, "renamedadmin"),
                     await StartEnable2faAsync(Password)
                 })
        {
            using (response)
            {
                response.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
                JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
                body.GetProperty("detail").GetString().ShouldBe("Account is locked");
                body.GetProperty("retryAfterSeconds").GetInt32().ShouldBeGreaterThan(0);
            }
        }

        User unchanged = await GetUserAsync();
        unchanged.Username.ShouldBe(before.Username);
        unchanged.PasswordHash.ShouldBe(before.PasswordHash);
        unchanged.TotpSecret.ShouldBe(before.TotpSecret);
        unchanged.TotpEnabled.ShouldBeFalse();
        unchanged.FailedLoginAttempts.ShouldBe(1);
        unchanged.LockoutEnd.ShouldBe(lockoutEnd);

        _factory.Clock.Advance(TimeSpan.FromSeconds(3));

        using (HttpResponseMessage accepted = await ChangePasswordAsync(Password, "NewPassword123!"))
        {
            accepted.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        User changed = await GetUserAsync();
        new PasswordService().VerifyPassword("NewPassword123!", changed.PasswordHash).ShouldBeTrue();
        new PasswordService().VerifyPassword(Password, changed.PasswordHash).ShouldBeFalse();
        changed.FailedLoginAttempts.ShouldBe(0);
        changed.LockoutEnd.ShouldBeNull();
    }

    [Fact]
    public async Task PasswordChangeSuccess_KeepsFailuresWithTwoFactor()
    {
        await SetTotpAsync(enabled: true, secret: "JBSWY3DPEHPK3PXP");

        using (HttpResponseMessage wrong = await ChangePasswordAsync("wrong-password", "NewPassword123!"))
        {
            wrong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        User locked = await GetUserAsync();
        locked.FailedLoginAttempts.ShouldBe(1);
        DateTimeOffset lockoutEnd = locked.LockoutEnd!.Value;

        _factory.Clock.Advance(TimeSpan.FromSeconds(3));

        using (HttpResponseMessage accepted = await ChangePasswordAsync(Password, "NewPassword123!"))
        {
            accepted.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        User user = await GetUserAsync();
        new PasswordService().VerifyPassword("NewPassword123!", user.PasswordHash).ShouldBeTrue();
        user.FailedLoginAttempts.ShouldBe(1);
        user.LockoutEnd.ShouldBe(lockoutEnd);
    }

    [Fact]
    public async Task UsernameChangeSuccess_ResetsFailuresWithoutTwoFactor()
    {
        using (HttpResponseMessage wrong = await ChangePasswordAsync("wrong-password", "NewPassword123!"))
        {
            wrong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        (await GetUserAsync()).FailedLoginAttempts.ShouldBe(1);
        _factory.Clock.Advance(TimeSpan.FromSeconds(3));

        using (HttpResponseMessage accepted = await ChangeUsernameAsync(Password, "renamedadmin"))
        {
            accepted.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        User user = await GetUserAsync();
        user.Username.ShouldBe("renamedadmin");
        user.FailedLoginAttempts.ShouldBe(0);
        user.LockoutEnd.ShouldBeNull();
    }

    [Fact]
    public async Task Enable2faSuccess_ResetsFailures()
    {
        using (HttpResponseMessage wrong = await ChangePasswordAsync("wrong-password", "NewPassword123!"))
        {
            wrong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        (await GetUserAsync()).FailedLoginAttempts.ShouldBe(1);
        _factory.Clock.Advance(TimeSpan.FromSeconds(3));

        using (HttpResponseMessage accepted = await StartEnable2faAsync(Password))
        {
            accepted.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        User user = await GetUserAsync();
        user.TotpSecret.ShouldNotBeNullOrEmpty();
        user.FailedLoginAttempts.ShouldBe(0);
        user.LockoutEnd.ShouldBeNull();
    }

    [Fact]
    public async Task RequireCurrentPasswordFilterAndActionDoNotDeadlock()
    {
        HttpRequestMessage request = new(HttpMethod.Post, "/api/account/api-key/regenerate")
        {
            Content = JsonContent.Create(new { })
        };
        request.Headers.TryAddWithoutValidation(
            CurrentPasswordService.HeaderName, Uri.EscapeDataString(Password));

        await UsersContext.Lock.WaitAsync();
        bool held = true;
        try
        {
            Task<HttpResponseMessage> pending = _client.SendAsync(request);
            await Task.Delay(100);
            pending.IsCompleted.ShouldBeFalse();

            UsersContext.Lock.Release();
            held = false;

            using HttpResponseMessage response = await pending;
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        finally
        {
            if (held)
            {
                UsersContext.Lock.Release();
            }
        }

        bool acquired = UsersContext.Lock.Wait(0);
        acquired.ShouldBeTrue();
        if (acquired)
        {
            UsersContext.Lock.Release();
        }
    }

    [Fact]
    public async Task UnrelatedGeneralSettingChange_NeedsNoPassword()
    {
        JsonObject config = await GetGeneralConfigJsonAsync();
        config["dryRun"] = !config["dryRun"]!.GetValue<bool>();

        using HttpResponseMessage response = await _client.PutAsync(
            "/api/configuration/general", JsonContent.Create(config));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        GeneralConfig saved = await GetGeneralConfigAsync();
        saved.DryRun.ShouldBe(config["dryRun"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("disableAuthForLocalAddresses")]
    [InlineData("trustForwardedHeaders")]
    [InlineData("trustedNetworks")]
    public async Task AuthChangeWithoutPassword_IsRefusedAndNothingIsSaved(string field)
    {
        AuthConfig before = (await GetGeneralConfigAsync()).Auth;
        JsonObject config = await GetGeneralConfigJsonAsync();
        MutateAuthField(config, field);

        using HttpResponseMessage response = await _client.PutAsync(
            "/api/configuration/general", JsonContent.Create(config));

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("code").GetString().ShouldBe(CurrentPasswordService.PasswordRequiredCode);

        AuthConfig after = (await GetGeneralConfigAsync()).Auth;
        after.DisableAuthForLocalAddresses.ShouldBe(before.DisableAuthForLocalAddresses);
        after.TrustForwardedHeaders.ShouldBe(before.TrustForwardedHeaders);
        after.TrustedNetworks.ShouldBe(before.TrustedNetworks);
    }

    [Theory]
    [InlineData("disableAuthForLocalAddresses")]
    [InlineData("trustForwardedHeaders")]
    [InlineData("trustedNetworks")]
    public async Task AuthChangeWithWrongPassword_IsRefusedAndNothingIsSaved(string field)
    {
        AuthConfig before = (await GetGeneralConfigAsync()).Auth;
        JsonObject config = await GetGeneralConfigJsonAsync();
        MutateAuthField(config, field);

        HttpRequestMessage request = new(HttpMethod.Put, "/api/configuration/general")
        {
            Content = JsonContent.Create(config)
        };
        request.Headers.TryAddWithoutValidation(CurrentPasswordService.HeaderName, "wrong-password");

        using HttpResponseMessage response = await _client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("detail").GetString().ShouldBe("Invalid password");

        AuthConfig after = (await GetGeneralConfigAsync()).Auth;
        after.DisableAuthForLocalAddresses.ShouldBe(before.DisableAuthForLocalAddresses);
        after.TrustForwardedHeaders.ShouldBe(before.TrustForwardedHeaders);
        after.TrustedNetworks.ShouldBe(before.TrustedNetworks);
    }

    [Theory]
    [InlineData("disableAuthForLocalAddresses")]
    [InlineData("trustForwardedHeaders")]
    [InlineData("trustedNetworks")]
    public async Task AuthChangeWithRightPassword_IsSaved(string field)
    {
        JsonObject config = await GetGeneralConfigJsonAsync();
        MutateAuthField(config, field);

        HttpRequestMessage request = new(HttpMethod.Put, "/api/configuration/general")
        {
            Content = JsonContent.Create(config)
        };
        request.Headers.TryAddWithoutValidation(
            CurrentPasswordService.HeaderName, Uri.EscapeDataString(Password));

        using HttpResponseMessage response = await _client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        AuthConfig saved = (await GetGeneralConfigAsync()).Auth;
        switch (field)
        {
            case "disableAuthForLocalAddresses":
                saved.DisableAuthForLocalAddresses.ShouldBeFalse();
                break;
            case "trustForwardedHeaders":
                saved.TrustForwardedHeaders.ShouldBeTrue();
                break;
            case "trustedNetworks":
                saved.TrustedNetworks.ShouldBe(["10.0.0.0/8"]);
                break;
        }
    }

    [Theory]
    [InlineData("jwt")]
    [InlineData("apikey")]
    public async Task EnablingTheBypass_RequiresPassword(string authMode)
    {
        JsonObject configJson = await GetGeneralConfigJsonAsync();
        configJson["auth"]!["disableAuthForLocalAddresses"] = true;

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            DataContext dataContext = scope.ServiceProvider.GetRequiredService<DataContext>();
            GeneralConfig config = await dataContext.GeneralConfigs.FirstAsync();
            config.Auth.DisableAuthForLocalAddresses = false;
            await dataContext.SaveChangesAsync();
        }

        HttpRequestMessage refusedRequest = new(HttpMethod.Put, "/api/configuration/general")
        {
            Content = JsonContent.Create(configJson)
        };
        await AddAuthorizationAsync(refusedRequest, authMode);

        using (HttpResponseMessage refused = await _client.SendAsync(refusedRequest))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            JsonElement body = await refused.Content.ReadFromJsonAsync<JsonElement>();
            body.GetProperty("code").GetString().ShouldBe(CurrentPasswordService.PasswordRequiredCode);
        }

        (await GetGeneralConfigAsync()).Auth.DisableAuthForLocalAddresses.ShouldBeFalse();

        HttpRequestMessage acceptedRequest = new(HttpMethod.Put, "/api/configuration/general")
        {
            Content = JsonContent.Create(configJson)
        };
        await AddAuthorizationAsync(acceptedRequest, authMode);
        acceptedRequest.Headers.TryAddWithoutValidation(
            CurrentPasswordService.HeaderName, Uri.EscapeDataString(Password));

        using HttpResponseMessage accepted = await _client.SendAsync(acceptedRequest);

        accepted.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await GetGeneralConfigAsync()).Auth.DisableAuthForLocalAddresses.ShouldBeTrue();
    }

    [Theory]
    [InlineData("""{"auth":null}""")]
    [InlineData("""{"auth":{"trustedNetworks":null}}""")]
    public async Task NullAuthProperties_BehaveLikeMain(string json)
    {
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            DataContext dataContext = scope.ServiceProvider.GetRequiredService<DataContext>();
            GeneralConfig config = await dataContext.GeneralConfigs.FirstAsync();
            config.Auth.DisableAuthForLocalAddresses = false;
            config.Auth.TrustForwardedHeaders = false;
            config.Auth.TrustedNetworks = [];
            await dataContext.SaveChangesAsync();
        }

        HttpRequestMessage request = new(HttpMethod.Put, "/api/configuration/general")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        await AddJwtAsync(request);

        using HttpResponseMessage response = await _client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        AuthConfig saved = (await GetGeneralConfigAsync()).Auth;
        saved.DisableAuthForLocalAddresses.ShouldBeFalse();
        saved.TrustForwardedHeaders.ShouldBeFalse();
        saved.TrustedNetworks.ShouldBeEmpty();
    }

    private HttpRequestMessage BuildRequest(string action)
    {
        return action switch
        {
            "get-api-key" => new HttpRequestMessage(HttpMethod.Get, "/api/account/api-key"),
            "regenerate-api-key" => new HttpRequestMessage(HttpMethod.Post, "/api/account/api-key/regenerate")
            {
                Content = JsonContent.Create(new { })
            },
            "plex-link" => new HttpRequestMessage(HttpMethod.Post, "/api/account/plex/link")
            {
                Content = JsonContent.Create(new { })
            },
            "plex-link-verify" => new HttpRequestMessage(HttpMethod.Post, "/api/account/plex/link/verify")
            {
                Content = JsonContent.Create(new { pinId = 1 })
            },
            "update-oidc" => new HttpRequestMessage(HttpMethod.Put, "/api/account/oidc")
            {
                Content = JsonContent.Create(new { enabled = false })
            },
            "oidc-link" => new HttpRequestMessage(HttpMethod.Post, "/api/account/oidc/link"),
            "plex-unlink" => new HttpRequestMessage(HttpMethod.Delete, "/api/account/plex/link"),
            "oidc-unlink" => new HttpRequestMessage(HttpMethod.Delete, "/api/account/oidc/link"),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
        };
    }

    private static void MutateAuthField(JsonObject config, string field)
    {
        JsonObject auth = config["auth"]!.AsObject();
        switch (field)
        {
            case "disableAuthForLocalAddresses":
                auth[field] = !auth[field]!.GetValue<bool>();
                break;
            case "trustForwardedHeaders":
                auth[field] = !auth[field]!.GetValue<bool>();
                break;
            case "trustedNetworks":
                auth[field] = new JsonArray("10.0.0.0/8");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(field), field, null);
        }
    }

    private async Task<HttpResponseMessage> ChangePasswordAsync(string currentPassword, string newPassword)
    {
        HttpRequestMessage request = new(HttpMethod.Put, "/api/account/password")
        {
            Content = JsonContent.Create(new { currentPassword, newPassword })
        };
        await AddJwtAsync(request);
        return await _client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> ChangeUsernameAsync(string currentPassword, string newUsername)
    {
        HttpRequestMessage request = new(HttpMethod.Put, "/api/account/username")
        {
            Content = JsonContent.Create(new { currentPassword, newUsername })
        };
        await AddJwtAsync(request);
        return await _client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> StartEnable2faAsync(string password)
    {
        HttpRequestMessage request = new(HttpMethod.Post, "/api/account/2fa/enable")
        {
            Content = JsonContent.Create(new { password })
        };
        await AddJwtAsync(request);
        return await _client.SendAsync(request);
    }

    private async Task<JsonObject> GetGeneralConfigJsonAsync()
    {
        using HttpResponseMessage response = await _client.GetAsync("/api/configuration/general");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonNode node = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        return node.AsObject();
    }

    private async Task<GeneralConfig> GetGeneralConfigAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DataContext dataContext = scope.ServiceProvider.GetRequiredService<DataContext>();
        return await dataContext.GeneralConfigs.AsNoTracking().FirstAsync();
    }

    private async Task<User> GetUserAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        UsersContext usersContext = scope.ServiceProvider.GetRequiredService<UsersContext>();
        return await usersContext.Users.AsNoTracking().FirstAsync();
    }

    private async Task SetTotpAsync(bool enabled, string secret)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        UsersContext usersContext = scope.ServiceProvider.GetRequiredService<UsersContext>();
        User user = await usersContext.Users.FirstAsync();
        user.TotpEnabled = enabled;
        user.TotpSecret = secret;
        await usersContext.SaveChangesAsync();
    }

    private async Task AttemptWrongCurrentPasswordAsync()
    {
        HttpRequestMessage request = BuildRequest("get-api-key");
        request.Headers.TryAddWithoutValidation(CurrentPasswordService.HeaderName, "wrong-password");
        using HttpResponseMessage response = await _client.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    private async Task ConfirmPasswordAsync()
    {
        HttpRequestMessage request = BuildRequest("get-api-key");
        request.Headers.TryAddWithoutValidation(
            CurrentPasswordService.HeaderName, Uri.EscapeDataString(Password));
        using HttpResponseMessage response = await _client.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private async Task<int> SubmitWrongTwoFactorCodeAsync()
    {
        string code = TotpTestHelper.GenerateTotpCode("JBSWY3DPEHPK3PXP");
        string wrongCode = ((int.Parse(code) + 1) % 1_000_000).ToString("D6");

        using HttpResponseMessage login = await _client.PostAsJsonAsync("/api/auth/login", new
        {
            username = Username,
            password = Password
        });
        login.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonElement loginBody = await login.Content.ReadFromJsonAsync<JsonElement>();
        loginBody.GetProperty("requiresTwoFactor").GetBoolean().ShouldBeTrue();
        string loginToken = loginBody.GetProperty("loginToken").GetString()!;

        using HttpResponseMessage verify = await _client.PostAsJsonAsync("/api/auth/login/2fa", new
        {
            loginToken,
            code = wrongCode,
            isRecoveryCode = false
        });
        verify.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        JsonElement body = await verify.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("retryAfterSeconds").GetInt32();
    }

    private async Task SetPasswordHashAsync(string passwordHash)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        UsersContext usersContext = scope.ServiceProvider.GetRequiredService<UsersContext>();
        User user = await usersContext.Users.FirstAsync();
        user.PasswordHash = passwordHash;
        await usersContext.SaveChangesAsync();
    }

    private async Task AddJwtAsync(HttpRequestMessage request)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await CreateAccessTokenAsync());
    }

    private async Task AddAuthorizationAsync(HttpRequestMessage request, string authMode)
    {
        if (authMode == "jwt")
        {
            await AddJwtAsync(request);
            return;
        }

        request.Headers.Add("X-Api-Key", ApiKey);
    }

    private async Task<string> CreateAccessTokenAsync()
    {
        User user = await GetUserAsync();
        using IServiceScope scope = _factory.Services.CreateScope();
        IJwtService jwtService = scope.ServiceProvider.GetRequiredService<IJwtService>();
        return jwtService.GenerateAccessToken(user);
    }

    public sealed class SensitiveActionFactory : CustomWebApplicationFactory
    {
        public IPlexAuthService PlexAuthService { get; } = Substitute.For<IPlexAuthService>();

        public IOidcAuthService OidcAuthService { get; } = Substitute.For<IOidcAuthService>();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IPlexAuthService>();
                services.AddSingleton(PlexAuthService);

                services.RemoveAll<IOidcAuthService>();
                services.AddSingleton(OidcAuthService);
            });

            builder.ConfigureServices(services =>
                services.AddSingleton<IStartupFilter, LoopbackCallerFilter>());
        }
    }

    private sealed class LoopbackCallerFilter : IStartupFilter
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
