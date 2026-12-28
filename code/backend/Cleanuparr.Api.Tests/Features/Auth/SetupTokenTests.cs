using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Infrastructure.Features.Auth;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Shouldly;

namespace Cleanuparr.Api.Tests.Features.Auth;

/// <summary>
/// Covers the setup-token guard on the first-run setup endpoints.
/// </summary>
[Collection("Auth Integration Tests")]
[TestCaseOrderer("Cleanuparr.Api.Tests.PriorityOrderer", "Cleanuparr.Api.Tests")]
public class SetupTokenTests : IClassFixture<SetupTokenTests.SetupTokenFactory>
{
    private const string Username = "setuptokenadmin";
    private const string Password = "SetupTokenPassword123!";
    private const string SetupTokenHeader = "X-Setup-Token";
    private const string InvalidTokenMessage = "Invalid or expired setup token";

    private readonly SetupTokenFactory _factory;
    private readonly HttpClient _client;

    private static Guid _userId;
    private static string _setupToken = "";
    private static string _totpSecret = "";

    public SetupTokenTests(SetupTokenFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact, TestPriority(0)]
    public async Task Setup_CreateAccount_ReturnsUserIdAndSetupToken()
    {
        HttpResponseMessage response = await _client.PostAsJsonAsync("/api/auth/setup/account", new
        {
            username = Username,
            password = Password
        });

        response.StatusCode.ShouldBe(HttpStatusCode.Created);

        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        _userId = body.GetProperty("userId").GetGuid();
        _setupToken = body.GetProperty("setupToken").GetString()!;
        _userId.ShouldNotBe(Guid.Empty);
        _setupToken.ShouldNotBeNullOrEmpty();
    }

    [Fact, TestPriority(1)]
    public async Task Setup_Generate2fa_WithSetupToken_Succeeds()
    {
        HttpResponseMessage response = await PostAsSetupAsync("/api/auth/setup/2fa/generate", _setupToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        _totpSecret = body.GetProperty("secret").GetString()!;
        _totpSecret.ShouldNotBeNullOrEmpty();
        body.GetProperty("recoveryCodes").GetArrayLength().ShouldBe(10);
    }

    [Fact, TestPriority(2)]
    public async Task Setup_Generate2fa_WithoutValidSetupToken_IsRefusedAndKeepsTheSecretAndRecoveryCodes()
    {
        (string Secret, List<string> RecoveryHashes) before = await ReadTotpStateAsync();

        await AssertInvalidTokensRefusedAsync("/api/auth/setup/2fa/generate");

        (string Secret, List<string> RecoveryHashes) after = await ReadTotpStateAsync();
        after.Secret.ShouldBe(before.Secret);
        after.RecoveryHashes.ShouldBe(before.RecoveryHashes);
        after.RecoveryHashes.Count.ShouldBe(10);
    }

    [Fact, TestPriority(3)]
    public async Task Setup_Verify2fa_WithoutValidSetupToken_IsRefused()
    {
        string code = TotpTestHelper.GenerateTotpCode(_totpSecret);

        await AssertInvalidTokensRefusedAsync("/api/auth/setup/2fa/verify", new { code });

        User user = await CurrentUserAsync();
        user.TotpEnabled.ShouldBeFalse();
    }

    [Fact, TestPriority(4)]
    public async Task Setup_PlexPin_WithoutValidSetupToken_IsRefusedBeforeCallingPlex()
    {
        await AssertInvalidTokensRefusedAsync("/api/auth/setup/plex/pin");

        await _factory.PlexAuthService.DidNotReceive().RequestPin(Arg.Any<string?>());
    }

    [Fact, TestPriority(5)]
    public async Task Setup_PlexVerify_WithoutValidSetupToken_IsRefusedBeforeCallingPlex()
    {
        await AssertInvalidTokensRefusedAsync("/api/auth/setup/plex/verify", new { pinId = 1 });

        await _factory.PlexAuthService.DidNotReceive().CheckPin(Arg.Any<int>());
        await _factory.PlexAuthService.DidNotReceive().GetAccount(Arg.Any<string>());
    }

    [Fact, TestPriority(6)]
    public async Task FullSetup_WithSetupToken_Succeeds()
    {
        _factory.PlexAuthService.RequestPin().Returns(new PlexPinResult
        {
            PinId = 77,
            PinCode = "ABC123",
            AuthUrl = "https://plex.tv/auth"
        });
        _factory.PlexAuthService.CheckPin(77).Returns(new PlexPinCheckResult
        {
            Completed = true,
            AuthToken = "plex-token"
        });
        _factory.PlexAuthService.GetAccount("plex-token").Returns(new PlexAccountInfo
        {
            AccountId = "plex-account",
            Username = "plex-user",
            Email = "plex@example.com"
        });

        HttpResponseMessage verifyResponse = await PostAsSetupAsync(
            "/api/auth/setup/2fa/verify",
            _setupToken,
            new { code = TotpTestHelper.GenerateTotpCode(_totpSecret) });
        verifyResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage pinResponse = await PostAsSetupAsync("/api/auth/setup/plex/pin", _setupToken);
        pinResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonElement pinBody = await pinResponse.Content.ReadFromJsonAsync<JsonElement>();
        pinBody.GetProperty("pinId").GetInt32().ShouldBe(77);

        HttpResponseMessage plexVerifyResponse = await PostAsSetupAsync(
            "/api/auth/setup/plex/verify",
            _setupToken,
            new { pinId = 77 });
        plexVerifyResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonElement plexVerifyBody = await plexVerifyResponse.Content.ReadFromJsonAsync<JsonElement>();
        plexVerifyBody.GetProperty("completed").GetBoolean().ShouldBeTrue();

        HttpResponseMessage completeResponse = await PostAsSetupAsync("/api/auth/setup/complete", _setupToken);
        completeResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        User user = await CurrentUserAsync();
        user.SetupCompleted.ShouldBeTrue();
        user.TotpEnabled.ShouldBeTrue();
        user.PlexAccountId.ShouldBe("plex-account");

        HttpResponseMessage statusResponse = await _client.GetAsync("/api/auth/status");
        JsonElement statusBody = await statusResponse.Content.ReadFromJsonAsync<JsonElement>();
        statusBody.GetProperty("setupCompleted").GetBoolean().ShouldBeTrue();
    }

    [Fact, TestPriority(7)]
    public async Task SetupToken_AsBearerToken_IsRefused()
    {
        using HttpClient bearerClient = _factory.CreateClient();
        bearerClient.AddCurrentPassword(Password);
        bearerClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _setupToken);

        HttpResponseMessage response = await bearerClient.GetAsync("/api/account/api-key");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact, TestPriority(8)]
    public async Task SetupToken_AsLoginToken_IsRefused()
    {
        HttpResponseMessage response = await _client.PostAsJsonAsync("/api/auth/login/2fa", new
        {
            loginToken = _setupToken,
            code = TotpTestHelper.GenerateTotpCode(_totpSecret),
            isRecoveryCode = false
        });

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("detail").GetString().ShouldBe("Invalid or expired login token");
    }

    private async Task AssertInvalidTokensRefusedAsync(string path, object? body = null)
    {
        (string Label, string? Token)[] cases =
        [
            ("missing token", null),
            ("login token", GetLoginToken()),
            ("access token", await GetAccessTokenAsync()),
            ("another user's setup token", GetSetupToken(Guid.NewGuid())),
        ];

        foreach ((string label, string? token) in cases)
        {
            HttpResponseMessage response = await PostAsSetupAsync(path, token, body);

            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"{path} accepted a {label}");
            JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            problem.GetProperty("detail").GetString().ShouldBe(InvalidTokenMessage);
        }
    }

    private async Task<HttpResponseMessage> PostAsSetupAsync(string path, string? setupToken, object? body = null)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, path);

        if (setupToken is not null)
        {
            request.Headers.Add(SetupTokenHeader, setupToken);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await _client.SendAsync(request);
    }

    private string GetLoginToken()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateLoginToken(_userId);
    }

    private string GetSetupToken(Guid userId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateSetupToken(userId);
    }

    private async Task<string> GetAccessTokenAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        UsersContext context = scope.ServiceProvider.GetRequiredService<UsersContext>();
        User user = await context.Users.AsNoTracking().FirstAsync();

        return scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(user);
    }

    private async Task<User> CurrentUserAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        UsersContext context = scope.ServiceProvider.GetRequiredService<UsersContext>();

        return await context.Users.AsNoTracking().FirstAsync();
    }

    private async Task<(string Secret, List<string> RecoveryHashes)> ReadTotpStateAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        UsersContext context = scope.ServiceProvider.GetRequiredService<UsersContext>();

        string secret = (await context.Users.AsNoTracking().FirstAsync()).TotpSecret;
        List<string> hashes = await context.RecoveryCodes
            .AsNoTracking()
            .OrderBy(r => r.Id)
            .Select(r => r.CodeHash)
            .ToListAsync();

        return (secret, hashes);
    }

    public sealed class SetupTokenFactory : CustomWebApplicationFactory
    {
        public IPlexAuthService PlexAuthService { get; } = Substitute.For<IPlexAuthService>();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IPlexAuthService>();
                services.AddSingleton(PlexAuthService);
            });
        }
    }
}
