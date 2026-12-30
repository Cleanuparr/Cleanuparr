using System.Security.Cryptography;
using System.Text;
using Cleanuparr.Api.Features.Auth;
using Cleanuparr.Api.Features.Auth.Contracts.Requests;
using Cleanuparr.Api.Features.Auth.Controllers;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Infrastructure.Features.Auth;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Shouldly;

namespace Cleanuparr.Api.Tests.Features.Auth;

[Collection("Auth Integration Tests")]
public sealed class AuthControllerLockingTests : IDisposable
{
    private const string Username = "admin";
    private const string CurrentPassword = "current-password";
    private const string PasswordHash = "old-hash";
    private const string RefreshTokenValue = "refresh-token-1";

    private readonly UsersContextTestDatabase _database;
    private readonly UsersContext _usersContext;
    private readonly AuthController _controller;
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly Guid _userId = Guid.NewGuid();
    private readonly User _seededUser;
    private readonly IPasswordService _passwordService = Substitute.For<IPasswordService>();
    private readonly ITotpService _totpService = Substitute.For<ITotpService>();
    private readonly IPlexAuthService _plexAuthService = Substitute.For<IPlexAuthService>();
    private readonly IOidcAuthService _oidcAuthService = Substitute.For<IOidcAuthService>();
    private readonly IJwtService _jwtService = Substitute.For<IJwtService>();

    public AuthControllerLockingTests()
    {
        _database = new UsersContextTestDatabase();
        _usersContext = _database.CreateContext();

        _seededUser = new User
        {
            Id = _userId,
            Username = Username,
            PasswordHash = PasswordHash,
            TotpSecret = "totp-secret",
            TotpEnabled = false,
            PlexAccountId = "plex-account",
            PlexUsername = "plex-user",
            ApiKey = "initial-api-key",
            SetupCompleted = true,
            CreatedAt = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero),
            UpdatedAt = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero),
            Oidc = new OidcConfig
            {
                Enabled = true,
                IssuerUrl = "https://oidc.test",
                ClientId = "client-id",
                ClientSecret = "client-secret",
                Scopes = "openid profile email",
                AuthorizedSubject = string.Empty,
                ProviderName = "OIDC",
                RedirectUrl = string.Empty,
                ExclusiveMode = false
            }
        };
        _usersContext.Users.Add(_seededUser);
        _usersContext.SaveChanges();

        _usersContext.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = _userId,
            TokenHash = HashToken(RefreshTokenValue),
            ExpiresAt = _clock.GetUtcNow().AddDays(7),
            CreatedAt = _clock.GetUtcNow()
        });
        _usersContext.SaveChanges();

        _passwordService.VerifyPassword(Arg.Any<string>(), Arg.Any<string>())
            .Returns(call => call.ArgAt<string>(0) == CurrentPassword && call.ArgAt<string>(1) == PasswordHash);
        _passwordService.HashPassword(Arg.Any<string>()).Returns("new-hash");

        _totpService.GenerateSecret().Returns("new-totp-secret");
        _totpService.GetQrCodeUri(Arg.Any<string>(), Arg.Any<string>()).Returns("otpauth://test");
        _totpService.GenerateRecoveryCodes(Arg.Any<int>()).Returns(["AAAA-BBBB"]);
        _totpService.HashRecoveryCode(Arg.Any<string>()).Returns("recovery-hash");
        _totpService.ValidateCode(Arg.Any<string>(), Arg.Any<string>()).Returns(true);
        _totpService.TryUseCode(Arg.Any<string>(), Arg.Any<string>()).Returns(true);
        _totpService.VerifyRecoveryCode(Arg.Any<string>(), Arg.Any<string>()).Returns(true);
        _totpService.VerifySecondFactor(Arg.Any<User>(), Arg.Any<string>()).Returns(true);

        _plexAuthService.RequestPin(Arg.Any<string?>()).Returns(new PlexPinResult
        {
            PinId = 1,
            PinCode = "123456",
            AuthUrl = "https://plex.test/auth"
        });
        _plexAuthService.CheckPin(Arg.Any<int>()).Returns(new PlexPinCheckResult
        {
            Completed = true,
            AuthToken = "plex-token"
        });
        _plexAuthService.GetAccount(Arg.Any<string>()).Returns(new PlexAccountInfo
        {
            AccountId = "plex-account",
            Username = "plex-user",
            Email = "plex@example.test"
        });

        _oidcAuthService.StartAuthorization(Arg.Any<string>(), Arg.Any<string?>()).Returns(new OidcAuthorizationResult
        {
            AuthorizationUrl = "https://idp.test/authorize",
            State = "state"
        });
        _oidcAuthService.HandleCallback(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>()).Returns(new OidcCallbackResult
        {
            Success = true,
            Subject = "selected-subject"
        });
        _oidcAuthService.StoreOneTimeCode(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>()).Returns("one-time-code");

        _jwtService.GenerateAccessToken(Arg.Any<User>()).Returns("access-token");
        _jwtService.GenerateLoginToken(Arg.Any<Guid>()).Returns("login-token");
        _jwtService.GenerateSetupToken(Arg.Any<Guid>()).Returns("setup-token");
        _jwtService.GenerateRefreshToken().Returns("new-refresh-token");
        _jwtService.ValidateLoginToken(Arg.Any<string>()).Returns(_userId);
        _jwtService.ValidateSetupToken(Arg.Any<string>()).Returns(_userId);
        _jwtService.ValidatePlexPinToken(Arg.Any<string?>()).Returns(7);
        _jwtService.GetOrCreateSigningKey().Returns([1, 2, 3, 4]);

        LoginAttemptTracker tracker = new(_usersContext, NullLogger<LoginAttemptTracker>.Instance, _clock);
        IWebHostEnvironment environment = Substitute.For<IWebHostEnvironment>();
        _controller = new AuthController(
            _usersContext,
            null!,
            _jwtService,
            _passwordService,
            _totpService,
            _plexAuthService,
            _oidcAuthService,
            tracker,
            NullLogger<AuthController>.Instance,
            environment,
            _clock);
        ControllerTestContext.Attach(_controller);
        _controller.ControllerContext.HttpContext.Request.Host = new HostString("localhost");
        _controller.ControllerContext.HttpContext.Request.Scheme = "https";
    }

    [Fact]
    public async Task CreateAccount_WaitsForLockAndReloadsSetupState()
    {
        await SetSeedSetupCompletedAsync(false);

        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.CreateAccount(new CreateAccountRequest { Username = Username, Password = CurrentPassword }),
            () => MutateUserAsync(user => user.SetupCompleted = true));

        StatusOf(result).ShouldBe(StatusCodes.Status409Conflict);
        AssertLockReleased();
    }

    [Fact]
    public async Task GenerateTotpSetup_WaitsForLockAndReloadsSetupState()
    {
        await SetSeedSetupCompletedAsync(false);

        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.GenerateTotpSetup("setup-token"),
            () => MutateUserAsync(user => user.SetupCompleted = true));

        StatusOf(result).ShouldBe(StatusCodes.Status409Conflict);
        AssertLockReleased();
    }

    [Fact]
    public async Task VerifyTotpSetup_WaitsForLockAndReloadsSetupState()
    {
        await SetSeedSetupCompletedAsync(false);

        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.VerifyTotpSetup(new VerifyTotpRequest { Code = "123456" }, "setup-token"),
            () => MutateUserAsync(user => user.SetupCompleted = true));

        StatusOf(result).ShouldBe(StatusCodes.Status409Conflict);
        AssertLockReleased();
    }

    [Fact]
    public async Task CompleteSetup_WaitsForLockAndReloadsSetupState()
    {
        await SetSeedSetupCompletedAsync(false);

        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.CompleteSetup(),
            () => MutateUserAsync(user => user.SetupCompleted = true));

        StatusOf(result).ShouldBe(StatusCodes.Status409Conflict);
        AssertLockReleased();
    }

    [Fact]
    public async Task Login_WaitsForLockAndRechecksExclusiveMode()
    {
        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.Login(new LoginRequest { Username = Username, Password = CurrentPassword }),
            () => MutateUserAsync(user => user.Oidc.ExclusiveMode = true));

        StatusOf(result).ShouldBe(StatusCodes.Status403Forbidden);
        AssertLockReleased();
    }

    [Fact]
    public async Task VerifyTwoFactor_WaitsForLockAndRechecksExclusiveMode()
    {
        await SetSeedTotpEnabledAsync(true);

        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.VerifyTwoFactor(new TwoFactorRequest { LoginToken = "login-token", Code = "123456" }),
            () => MutateUserAsync(user => user.Oidc.ExclusiveMode = true));

        StatusOf(result).ShouldBe(StatusCodes.Status403Forbidden);
        AssertLockReleased();
    }

    [Fact]
    public async Task RefreshToken_WaitsForLockAndUsesFreshTokenExpiry()
    {
        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.RefreshToken(new RefreshTokenRequest { RefreshToken = RefreshTokenValue }),
            () => MutateRefreshTokenAsync(token => token.ExpiresAt = _clock.GetUtcNow().AddMinutes(-1)));

        StatusOf(result).ShouldBe(StatusCodes.Status401Unauthorized);
        AssertLockReleased();
    }

    [Fact]
    public async Task Logout_WaitsForLockAndUsesFreshRevokedState()
    {
        DateTimeOffset concurrentRevocation = new(2025, 2, 1, 0, 0, 0, TimeSpan.Zero);
        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.Logout(new RefreshTokenRequest { RefreshToken = RefreshTokenValue }),
            () => MutateRefreshTokenAsync(token => token.RevokedAt = concurrentRevocation));

        result.ShouldBeOfType<OkObjectResult>();
        RefreshToken saved = await ReadRefreshTokenAsync();
        saved.RevokedAt.ShouldBe(concurrentRevocation);
        AssertLockReleased();
    }

    [Fact]
    public async Task VerifySetupPlexLink_WaitsForLockAndReloadsSetupState()
    {
        await SetSeedSetupCompletedAsync(false);

        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.VerifySetupPlexLink(new PlexPinRequest { PinId = 7 }, "setup-token"),
            () => MutateUserAsync(user => user.SetupCompleted = true));

        StatusOf(result).ShouldBe(StatusCodes.Status409Conflict);
        AssertLockReleased();
    }

    [Fact]
    public async Task VerifyPlexLogin_WaitsForLockAndRechecksExclusiveMode()
    {
        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.VerifyPlexLogin(new PlexLoginVerifyRequest { PinId = 7, PinToken = "pin-token" }),
            () => MutateUserAsync(user => user.Oidc.ExclusiveMode = true));

        StatusOf(result).ShouldBe(StatusCodes.Status403Forbidden);
        AssertLockReleased();
    }

    [Fact]
    public async Task OidcCallback_WaitsForLockAndUsesFreshAuthorizedSubject()
    {
        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.OidcCallback("code", "state", null),
            () => MutateUserAsync(user => user.Oidc.AuthorizedSubject = "other-subject"));

        result.ShouldBeOfType<RedirectResult>().Url.ShouldContain("oidc_error=unauthorized");
        AssertLockReleased();
    }

    [Fact]
    public async Task VerifySetupPlexLink_DoesNotHoldLockDuringPlexRequests()
    {
        await SetSeedSetupCompletedAsync(false);
        _plexAuthService.CheckPin(Arg.Any<int>()).Returns(_ =>
        {
            AssertLockFreeDuringProviderRequest();
            return Task.FromResult(new PlexPinCheckResult { Completed = true, AuthToken = "plex-token" });
        });
        _plexAuthService.GetAccount(Arg.Any<string>()).Returns(_ =>
        {
            AssertLockFreeDuringProviderRequest();
            return Task.FromResult(new PlexAccountInfo { AccountId = "plex-account", Username = "plex-user", Email = "plex@example.test" });
        });

        IActionResult result = await _controller.VerifySetupPlexLink(new PlexPinRequest { PinId = 7 }, "setup-token");

        result.ShouldBeOfType<OkObjectResult>();
        AssertLockReleased();
    }

    [Fact]
    public async Task VerifyPlexLogin_DoesNotHoldLockDuringPlexRequests()
    {
        _plexAuthService.CheckPin(Arg.Any<int>()).Returns(_ =>
        {
            AssertLockFreeDuringProviderRequest();
            return Task.FromResult(new PlexPinCheckResult { Completed = true, AuthToken = "plex-token" });
        });
        _plexAuthService.GetAccount(Arg.Any<string>()).Returns(_ =>
        {
            AssertLockFreeDuringProviderRequest();
            return Task.FromResult(new PlexAccountInfo { AccountId = "plex-account", Username = "plex-user", Email = "plex@example.test" });
        });

        IActionResult result = await _controller.VerifyPlexLogin(new PlexLoginVerifyRequest { PinId = 7, PinToken = "pin-token" });

        result.ShouldBeOfType<OkObjectResult>();
        AssertLockReleased();
    }

    [Fact]
    public async Task OidcCallback_DoesNotHoldLockDuringOidcRequest()
    {
        _oidcAuthService.HandleCallback(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>()).Returns(_ =>
        {
            AssertLockFreeDuringProviderRequest();
            return Task.FromResult(new OidcCallbackResult { Success = true, Subject = "selected-subject" });
        });

        IActionResult result = await _controller.OidcCallback("code", "state", null);

        result.ShouldBeOfType<RedirectResult>().Url.ShouldContain("code=one-time-code");
        AssertLockReleased();
    }

    private async Task SetSeedSetupCompletedAsync(bool setupCompleted)
    {
        _seededUser.SetupCompleted = setupCompleted;
        await _usersContext.SaveChangesAsync();
    }

    private async Task SetSeedTotpEnabledAsync(bool enabled)
    {
        _seededUser.TotpEnabled = enabled;
        await _usersContext.SaveChangesAsync();
    }

    private async Task<IActionResult> RunWhileHoldingLockAsync(
        Func<Task<IActionResult>> action,
        Func<Task> mutateWhileLocked)
    {
        await UsersContext.Lock.WaitAsync();
        bool held = true;
        try
        {
            Task<IActionResult> task = action();
            await Task.Delay(100);
            bool completedEarly = task.IsCompleted;
            if (!completedEarly)
            {
                await mutateWhileLocked();
            }

            UsersContext.Lock.Release();
            held = false;
            IActionResult result = await task;
            completedEarly.ShouldBeFalse("the action completed while UsersContext.Lock was held");
            return result;
        }
        finally
        {
            if (held)
            {
                UsersContext.Lock.Release();
            }
        }
    }

    private async Task MutateUserAsync(Action<User> mutate)
    {
        await using UsersContext context = _database.CreateContext();
        User user = await context.Users.FirstAsync(u => u.Id == _userId);
        mutate(user);
        await context.SaveChangesAsync();
    }

    private async Task MutateRefreshTokenAsync(Action<RefreshToken> mutate)
    {
        await using UsersContext context = _database.CreateContext();
        RefreshToken token = await context.RefreshTokens.FirstAsync();
        mutate(token);
        await context.SaveChangesAsync();
    }

    private async Task<RefreshToken> ReadRefreshTokenAsync()
    {
        await using UsersContext context = _database.CreateContext();
        return await context.RefreshTokens.AsNoTracking().FirstAsync();
    }

    private static string HashToken(string token)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(token);
        return Convert.ToBase64String(SHA256.HashData(bytes));
    }

    private static int StatusOf(IActionResult result)
    {
        return result switch
        {
            ObjectResult objectResult => objectResult.StatusCode ?? 0,
            StatusCodeResult statusCodeResult => statusCodeResult.StatusCode,
            _ => throw new InvalidOperationException($"Unexpected result type {result.GetType().Name}")
        };
    }

    private static void AssertLockReleased()
    {
        bool acquired = UsersContext.Lock.Wait(0);
        if (!acquired)
        {
            throw new InvalidOperationException("UsersContext.Lock was not released");
        }

        UsersContext.Lock.Release();
    }

    private static void AssertLockFreeDuringProviderRequest()
    {
        if (!UsersContext.Lock.Wait(0))
        {
            throw new InvalidOperationException("UsersContext.Lock was held during the provider request");
        }

        UsersContext.Lock.Release();
    }

    public void Dispose()
    {
        _usersContext.Dispose();
        _database.Dispose();
    }
}
