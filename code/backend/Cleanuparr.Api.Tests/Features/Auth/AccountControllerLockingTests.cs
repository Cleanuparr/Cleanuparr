using System.Security.Claims;
using Cleanuparr.Api.Features.Auth;
using Cleanuparr.Api.Features.Auth.Contracts.Requests;
using Cleanuparr.Api.Features.Auth.Controllers;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Infrastructure.Features.Auth;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Auth;
using Cleanuparr.Shared.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;

namespace Cleanuparr.Api.Tests.Features.Auth;

[Collection("Auth Integration Tests")]
public sealed class AccountControllerLockingTests : IDisposable
{
    private const string CurrentPassword = "current-password";
    private const string PasswordHash = "old-hash";

    private readonly UsersContextTestDatabase _database;
    private readonly UsersContext _usersContext;
    private readonly AccountController _controller;
    private readonly Guid _userId = Guid.NewGuid();
    private readonly IPasswordService _passwordService = Substitute.For<IPasswordService>();
    private readonly ITotpService _totpService = Substitute.For<ITotpService>();
    private readonly IPlexAuthService _plexAuthService = Substitute.For<IPlexAuthService>();
    private readonly IOidcAuthService _oidcAuthService = Substitute.For<IOidcAuthService>();

    public AccountControllerLockingTests()
    {
        _database = new UsersContextTestDatabase();
        _usersContext = _database.CreateContext();

        _usersContext.Users.Add(new User
        {
            Id = _userId,
            Username = "admin",
            PasswordHash = PasswordHash,
            TotpSecret = "totp-secret",
            TotpEnabled = false,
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
                AuthorizedSubject = "initial-subject",
                ProviderName = "OIDC",
                RedirectUrl = string.Empty,
                ExclusiveMode = false
            }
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
            Subject = "new-subject",
            InitiatorUserId = _userId.ToString()
        });

        LoginAttemptTracker tracker = new(_usersContext, NullLogger<LoginAttemptTracker>.Instance, TimeProvider.System);
        _controller = new AccountController(
            _usersContext,
            _passwordService,
            _totpService,
            _plexAuthService,
            _oidcAuthService,
            tracker,
            NullLogger<AccountController>.Instance,
            TimeProvider.System);
        ControllerTestContext.Attach(_controller);
        _controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(
            new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, _userId.ToString())], "Test"));
        _controller.ControllerContext.HttpContext.Request.Host = new HostString("localhost");
        _controller.ControllerContext.HttpContext.Request.Scheme = "https";
    }

    [Fact]
    public async Task ChangePassword_WaitsForLockAndUsesFreshPasswordHash()
    {
        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.ChangePassword(new ChangePasswordRequest
            {
                CurrentPassword = CurrentPassword,
                NewPassword = "new-password"
            }),
            () => MutateUserAsync(user => user.PasswordHash = "changed-hash"));

        StatusOf(result).ShouldBe(StatusCodes.Status400BadRequest);
        AssertLockReleased();
    }

    [Fact]
    public async Task ChangeUsername_WaitsForLockAndUsesFreshUsername()
    {
        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.ChangeUsername(new ChangeUsernameRequest
            {
                CurrentPassword = CurrentPassword,
                NewUsername = "renamed"
            }),
            () => MutateUserAsync(user => user.Username = "renamed"));

        StatusOf(result).ShouldBe(StatusCodes.Status400BadRequest);
        AssertLockReleased();
    }

    [Fact]
    public async Task Regenerate2fa_WaitsForLockAndUsesFreshPasswordHash()
    {
        await MutateUserAsync(user => user.TotpEnabled = true);

        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.Regenerate2fa(new Regenerate2faRequest
            {
                Password = CurrentPassword,
                TotpCode = "123456"
            }),
            () => MutateUserAsync(user => user.PasswordHash = "changed-hash"));

        StatusOf(result).ShouldBe(StatusCodes.Status400BadRequest);
        AssertLockReleased();
    }

    [Fact]
    public async Task Enable2fa_WaitsForLockAndUsesFreshEnabledState()
    {
        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.Enable2fa(new Enable2faRequest { Password = CurrentPassword }),
            () => MutateUserAsync(user => user.TotpEnabled = true));

        StatusOf(result).ShouldBe(StatusCodes.Status409Conflict);
        AssertLockReleased();
    }

    [Fact]
    public async Task VerifyEnable2fa_WaitsForLockAndUsesFreshEnabledState()
    {
        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.VerifyEnable2fa(new VerifyTotpRequest { Code = "123456" }),
            () => MutateUserAsync(user => user.TotpEnabled = true));

        StatusOf(result).ShouldBe(StatusCodes.Status409Conflict);
        AssertLockReleased();
    }

    [Fact]
    public async Task Disable2fa_WaitsForLockAndUsesFreshEnabledState()
    {
        await SetSeedTotpEnabledAsync(true);

        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.Disable2fa(new Disable2faRequest
            {
                Password = CurrentPassword,
                TotpCode = "123456"
            }),
            () => MutateUserAsync(user => user.TotpEnabled = false));

        StatusOf(result).ShouldBe(StatusCodes.Status400BadRequest);
        AssertLockReleased();
    }

    [Fact]
    public async Task RegenerateApiKey_WaitsForLockAndUsesFreshUser()
    {
        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.RegenerateApiKey(),
            () => MutateUserAsync(user => user.Username = "renamed-concurrently"));

        result.ShouldBeOfType<OkObjectResult>();
        User saved = await ReadUserAsync();
        saved.Username.ShouldBe("renamed-concurrently");
        saved.ApiKey.ShouldNotBe("initial-api-key");
        AssertLockReleased();
    }

    [Fact]
    public async Task StartPlexLink_WaitsForLockAndUsesFreshExclusiveMode()
    {
        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.StartPlexLink(),
            () => MutateUserAsync(user => user.Oidc.ExclusiveMode = true));

        StatusOf(result).ShouldBe(StatusCodes.Status403Forbidden);
        AssertLockReleased();
    }

    [Fact]
    public async Task VerifyPlexLink_WaitsForLockAndUsesFreshExclusiveMode()
    {
        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.VerifyPlexLink(new PlexPinRequest { PinId = 5 }),
            () => MutateUserAsync(user => user.Oidc.ExclusiveMode = true));

        StatusOf(result).ShouldBe(StatusCodes.Status403Forbidden);
        User saved = await ReadUserAsync();
        saved.PlexAccountId.ShouldBeNull();
        AssertLockReleased();
    }

    [Fact]
    public async Task UnlinkPlex_WaitsForLockAndUsesFreshExclusiveMode()
    {
        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.UnlinkPlex(),
            () => MutateUserAsync(user => user.Oidc.ExclusiveMode = true));

        StatusOf(result).ShouldBe(StatusCodes.Status403Forbidden);
        AssertLockReleased();
    }

    [Fact]
    public async Task UpdateOidcConfig_WaitsForLockAndReadsFreshIssuerUrl()
    {
        User seeded = await _usersContext.Users.FirstAsync();
        seeded.Oidc.IssuerUrl = "https://old.test";
        await _usersContext.SaveChangesAsync();

        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.UpdateOidcConfig(ValidOidcRequest() with
            {
                IssuerUrl = "https://new.test",
                ClientSecret = SensitiveDataHelper.Placeholder
            }),
            () => MutateUserAsync(user => user.Oidc.IssuerUrl = "https://new.test"));

        result.ShouldBeOfType<OkObjectResult>();
        User saved = await ReadUserAsync();
        saved.Oidc.IssuerUrl.ShouldBe("https://new.test");
        AssertLockReleased();
    }

    [Fact]
    public async Task StartOidcLink_WaitsForLockAndUsesFreshOidcConfig()
    {
        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.StartOidcLink(),
            () => MutateUserAsync(user => user.Oidc.Enabled = false));

        StatusOf(result).ShouldBe(StatusCodes.Status400BadRequest);
        AssertLockReleased();
    }

    [Fact]
    public async Task OidcLinkCallback_WaitsForLockAndUsesFreshOidcConfig()
    {
        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.OidcLinkCallback("code", "state", null),
            () => MutateUserAsync(user => user.Oidc.Enabled = false));

        result.ShouldBeOfType<RedirectResult>().Url.ShouldContain("oidc_link_error=failed");
        User saved = await ReadUserAsync();
        saved.Oidc.AuthorizedSubject.ShouldBe("initial-subject");
        AssertLockReleased();
    }

    [Fact]
    public async Task UnlinkOidc_WaitsForLockAndUsesFreshUser()
    {
        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.UnlinkOidc(),
            () => MutateUserAsync(user => user.Oidc.Enabled = false));

        result.ShouldBeOfType<OkObjectResult>();
        User saved = await ReadUserAsync();
        saved.Oidc.AuthorizedSubject.ShouldBe(string.Empty);
        saved.Oidc.Enabled.ShouldBeFalse();
        AssertLockReleased();
    }

    [Fact]
    public async Task RecordFeatureViews_WaitsForLockAndUsesFreshUser()
    {
        DateTimeOffset updatedCreatedAt = new(2025, 6, 1, 0, 0, 0, TimeSpan.Zero);
        IActionResult result = await RunWhileHoldingLockAsync(
            () => _controller.RecordFeatureViews(new RecordFeatureViewsRequest { FeatureIds = ["feature-x"] }),
            () => MutateUserAsync(user => user.CreatedAt = updatedCreatedAt));

        result.ShouldBeOfType<OkObjectResult>();
        ResponseContract.Body(result).GetProperty("createdAt").GetDateTimeOffset().ShouldBe(updatedCreatedAt);
        AssertLockReleased();
    }

    [Fact]
    public async Task StartPlexLink_DoesNotHoldLockDuringPlexRequest()
    {
        _plexAuthService.RequestPin(Arg.Any<string?>()).Returns(_ =>
        {
            AssertLockFreeDuringProviderRequest();
            return Task.FromResult(new PlexPinResult { PinId = 1, PinCode = "123456", AuthUrl = "https://plex.test/auth" });
        });

        IActionResult result = await _controller.StartPlexLink();

        result.ShouldBeOfType<OkObjectResult>();
        AssertLockReleased();
    }

    [Fact]
    public async Task VerifyPlexLink_DoesNotHoldLockDuringPlexRequests()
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

        IActionResult result = await _controller.VerifyPlexLink(new PlexPinRequest { PinId = 5 });

        result.ShouldBeOfType<OkObjectResult>();
        AssertLockReleased();
    }

    [Fact]
    public async Task StartOidcLink_DoesNotHoldLockDuringOidcRequest()
    {
        _oidcAuthService.StartAuthorization(Arg.Any<string>(), Arg.Any<string?>()).Returns(_ =>
        {
            AssertLockFreeDuringProviderRequest();
            return Task.FromResult(new OidcAuthorizationResult { AuthorizationUrl = "https://idp.test/authorize", State = "state" });
        });

        IActionResult result = await _controller.StartOidcLink();

        result.ShouldBeOfType<OkObjectResult>();
        AssertLockReleased();
    }

    [Fact]
    public async Task OidcLinkCallback_DoesNotHoldLockDuringOidcRequest()
    {
        _oidcAuthService.HandleCallback(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>()).Returns(_ =>
        {
            AssertLockFreeDuringProviderRequest();
            return Task.FromResult(new OidcCallbackResult
            {
                Success = true,
                Subject = "new-subject",
                InitiatorUserId = _userId.ToString()
            });
        });

        IActionResult result = await _controller.OidcLinkCallback("code", "state", null);

        result.ShouldBeOfType<RedirectResult>().Url.ShouldContain("oidc_link=success");
        AssertLockReleased();
    }

    private static UpdateOidcConfigRequest ValidOidcRequest() => new()
    {
        Enabled = true,
        IssuerUrl = "https://oidc.test",
        ClientId = "new-client",
        ClientSecret = "new-secret",
        Scopes = "openid email",
        ProviderName = "OIDC",
        RedirectUrl = string.Empty,
        ExclusiveMode = false
    };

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

    private async Task SetSeedTotpEnabledAsync(bool enabled)
    {
        User seeded = await _usersContext.Users.FirstAsync(u => u.Id == _userId);
        seeded.TotpEnabled = enabled;
        await _usersContext.SaveChangesAsync();
    }

    private async Task MutateUserAsync(Action<User> mutate)
    {
        await using UsersContext context = _database.CreateContext();
        User user = await context.Users.FirstAsync(u => u.Id == _userId);
        mutate(user);
        await context.SaveChangesAsync();
    }

    private async Task<User> ReadUserAsync()
    {
        await using UsersContext context = _database.CreateContext();
        return await context.Users.AsNoTracking().FirstAsync(u => u.Id == _userId);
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
