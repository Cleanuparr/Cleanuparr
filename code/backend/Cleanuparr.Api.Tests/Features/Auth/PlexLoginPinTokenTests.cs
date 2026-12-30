using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cleanuparr.Infrastructure.Features.Auth;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;

namespace Cleanuparr.Api.Tests.Features.Auth;

[Collection("Auth Integration Tests")]
public sealed class PlexLoginPinTokenTests : IClassFixture<PlexLoginPinTokenTests.PlexFactory>
{
    private const string Username = "plexpinadmin";
    private const string Password = "PlexPinPassword123!";
    private const string ExpiredMessage = "Plex login expired. Start again.";

    private readonly PlexFactory _factory;

    public PlexLoginPinTokenTests(PlexFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PlexPin_ReturnsPinToken()
    {
        await _factory.EnsureSeededAsync();
        using HttpClient client = _factory.CreateClient();

        (_, string? pinToken, JsonElement body) = await RequestPinAsync(client);

        body.TryGetProperty("pinToken", out JsonElement tokenElement).ShouldBeTrue();
        tokenElement.GetString().ShouldNotBeNullOrWhiteSpace();
        pinToken.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task PlexVerify_FromAnotherClientWithOnlyThePinId_Returns401BeforePlexIsAsked()
    {
        await _factory.EnsureSeededAsync();
        using HttpClient firstClient = _factory.CreateClient();
        (int pinId, _, _) = await RequestPinAsync(firstClient);
        int checkCallsBefore = _factory.PlexAuthService.CheckPinCalls;
        int accountCallsBefore = _factory.PlexAuthService.GetAccountCalls;

        using HttpClient secondClient = _factory.CreateClient();
        HttpResponseMessage response = await PostVerifyAsync(secondClient, pinId, includePinToken: false);

        await AssertExpiredAsync(response);
        _factory.PlexAuthService.CheckPinCalls.ShouldBe(checkCallsBefore);
        _factory.PlexAuthService.GetAccountCalls.ShouldBe(accountCallsBefore);
    }

    [Fact]
    public async Task PlexVerify_WithMissingOrNullPinToken_Returns401BeforePlexIsAsked()
    {
        await _factory.EnsureSeededAsync();
        using HttpClient client = _factory.CreateClient();
        (int pinId, _, _) = await RequestPinAsync(client);
        int checkCallsBefore = _factory.PlexAuthService.CheckPinCalls;

        HttpResponseMessage missing = await PostVerifyAsync(client, pinId, includePinToken: false);
        HttpResponseMessage nullToken = await PostVerifyAsync(client, pinId, pinToken: null);

        await AssertExpiredAsync(missing);
        await AssertExpiredAsync(nullToken);
        _factory.PlexAuthService.CheckPinCalls.ShouldBe(checkCallsBefore);
    }

    [Fact]
    public async Task PlexVerify_WithInvalidPinToken_Returns401BeforePlexIsAsked()
    {
        await _factory.EnsureSeededAsync();
        using HttpClient client = _factory.CreateClient();
        (int pinId, _, _) = await RequestPinAsync(client);
        int checkCallsBefore = _factory.PlexAuthService.CheckPinCalls;

        HttpResponseMessage response = await PostVerifyAsync(client, pinId, "not-a-token");

        await AssertExpiredAsync(response);
        _factory.PlexAuthService.CheckPinCalls.ShouldBe(checkCallsBefore);
    }

    [Fact]
    public async Task PlexVerify_WithPinTokenForAnotherPin_Returns401BeforePlexIsAsked()
    {
        await _factory.EnsureSeededAsync();
        using HttpClient client = _factory.CreateClient();
        (int firstPinId, string? firstPinToken, _) = await RequestPinAsync(client);
        (int secondPinId, _, _) = await RequestPinAsync(client);
        int checkCallsBefore = _factory.PlexAuthService.CheckPinCalls;

        HttpResponseMessage response = await PostVerifyAsync(client, secondPinId, firstPinToken);

        await AssertExpiredAsync(response);
        _factory.PlexAuthService.CheckPinCalls.ShouldBe(checkCallsBefore);
        firstPinId.ShouldNotBe(secondPinId);
    }

    [Fact]
    public async Task PlexVerify_WithNonPinToken_Returns401BeforePlexIsAsked()
    {
        await _factory.EnsureSeededAsync();
        using HttpClient client = _factory.CreateClient();
        (int pinId, _, _) = await RequestPinAsync(client);
        int checkCallsBefore = _factory.PlexAuthService.CheckPinCalls;

        User user;
        IJwtService jwtService;
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            UsersContext context = scope.ServiceProvider.GetRequiredService<UsersContext>();
            user = await context.Users.AsNoTracking().FirstAsync();
            jwtService = scope.ServiceProvider.GetRequiredService<IJwtService>();
        }

        string[] tokens =
        [
            jwtService.GenerateAccessToken(user),
            jwtService.GenerateLoginToken(user.Id),
            jwtService.GenerateSetupToken(user.Id)
        ];

        foreach (string token in tokens)
        {
            HttpResponseMessage response = await PostVerifyAsync(client, pinId, token);
            await AssertExpiredAsync(response);
        }

        _factory.PlexAuthService.CheckPinCalls.ShouldBe(checkCallsBefore);
    }

    [Fact]
    public async Task PlexVerify_WithMatchingPinToken_CompletesLogin_Control()
    {
        await _factory.EnsureSeededAsync();
        using HttpClient client = _factory.CreateClient();
        (int pinId, string? pinToken, _) = await RequestPinAsync(client);

        using HttpClient callbackClient = _factory.CreateClient();
        HttpResponseMessage response = await PostVerifyAsync(callbackClient, pinId, pinToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("completed").GetBoolean().ShouldBeTrue();
        body.GetProperty("tokens").GetProperty("accessToken").GetString().ShouldNotBeNullOrWhiteSpace();
    }

    private static async Task<(int PinId, string? PinToken, JsonElement Body)> RequestPinAsync(HttpClient client)
    {
        HttpResponseMessage response = await client.PostAsync("/api/auth/login/plex/pin", null);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        int pinId = body.GetProperty("pinId").GetInt32();
        string? pinToken = body.TryGetProperty("pinToken", out JsonElement tokenElement)
            ? tokenElement.GetString()
            : null;

        return (pinId, pinToken, body);
    }

    private static Task<HttpResponseMessage> PostVerifyAsync(
        HttpClient client,
        int pinId,
        string? pinToken = null,
        bool includePinToken = true)
    {
        Dictionary<string, object?> payload = new() { ["pinId"] = pinId };
        if (includePinToken)
        {
            payload["pinToken"] = pinToken;
        }

        return client.PostAsJsonAsync("/api/auth/login/plex/verify", payload);
    }

    private static async Task AssertExpiredAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("detail").GetString().ShouldBe(ExpiredMessage);
    }

    public sealed class PlexFactory : CustomWebApplicationFactory
    {
        public FakePlexAuthService PlexAuthService { get; } = new();

        private readonly SemaphoreSlim _seedLock = new(1, 1);
        private bool _seeded;

        public async Task EnsureSeededAsync()
        {
            await _seedLock.WaitAsync();
            try
            {
                if (_seeded)
                {
                    return;
                }

                using HttpClient client = CreateClient();
                HttpResponseMessage create = await client.PostAsJsonAsync("/api/auth/setup/account", new
                {
                    username = Username,
                    password = Password
                });
                create.StatusCode.ShouldBe(HttpStatusCode.Created);
                HttpResponseMessage complete = await client.PostAsJsonAsync("/api/auth/setup/complete", new { });
                complete.StatusCode.ShouldBe(HttpStatusCode.OK);
                await LinkPlexAccountAsync();
                _seeded = true;
            }
            finally
            {
                _seedLock.Release();
            }
        }

        private async Task LinkPlexAccountAsync()
        {
            using IServiceScope scope = Services.CreateScope();
            UsersContext context = scope.ServiceProvider.GetRequiredService<UsersContext>();
            User user = await context.Users.FirstAsync();
            user.PlexAccountId = FakePlexAuthService.LinkedAccountId;
            user.PlexUsername = "plexuser";
            user.PlexEmail = "plex@example.com";
            user.PlexAuthToken = "linked-token";
            await context.SaveChangesAsync();
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IPlexAuthService>();
                services.AddSingleton<IPlexAuthService>(PlexAuthService);
            });
        }
    }

    public sealed class FakePlexAuthService : IPlexAuthService
    {
        public const string LinkedAccountId = "42";

        private int _nextPinId = 100;
        private int _checkPinCalls;
        private int _getAccountCalls;
        private readonly ConcurrentDictionary<int, string> _pins = new();
        private readonly ConcurrentDictionary<int, string> _tokens = new();

        public int CheckPinCalls => Volatile.Read(ref _checkPinCalls);
        public int GetAccountCalls => Volatile.Read(ref _getAccountCalls);

        public Task<PlexPinResult> RequestPin(string? forwardUrl = null)
        {
            int pinId = Interlocked.Increment(ref _nextPinId);
            _pins[pinId] = $"code-{pinId}";
            return Task.FromResult(new PlexPinResult
            {
                PinId = pinId,
                PinCode = _pins[pinId],
                AuthUrl = $"https://app.plex.tv/auth#?code=code-{pinId}"
            });
        }

        public Task<PlexPinCheckResult> CheckPin(int pinId)
        {
            Interlocked.Increment(ref _checkPinCalls);
            if (!_pins.ContainsKey(pinId))
            {
                return Task.FromResult(new PlexPinCheckResult { Completed = false });
            }

            string token = _tokens.GetOrAdd(pinId, id => $"token-{id}");
            return Task.FromResult(new PlexPinCheckResult
            {
                Completed = true,
                AuthToken = token
            });
        }

        public Task<PlexAccountInfo> GetAccount(string authToken)
        {
            Interlocked.Increment(ref _getAccountCalls);
            return Task.FromResult(new PlexAccountInfo
            {
                AccountId = LinkedAccountId,
                Username = "plexuser",
                Email = "plex@example.com"
            });
        }
    }
}
