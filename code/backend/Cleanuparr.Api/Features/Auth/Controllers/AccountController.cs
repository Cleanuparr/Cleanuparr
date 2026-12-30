using System.Security.Claims;
using System.Security.Cryptography;
using Cleanuparr.Api.Extensions;
using Cleanuparr.Api.Features.Auth.Contracts.Requests;
using Cleanuparr.Api.Features.Auth.Contracts.Responses;
using Cleanuparr.Api.Filters;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.Auth;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Auth;
using Cleanuparr.Shared.Configuration;
using Cleanuparr.Shared.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Cleanuparr.Api.Features.Auth.Controllers;

[ApiController]
[Route("api/account")]
[Authorize]
[NoCache]
public sealed class AccountController : ControllerBase
{
    private readonly UsersContext _usersContext;
    private readonly IPasswordService _passwordService;
    private readonly ITotpService _totpService;
    private readonly IPlexAuthService _plexAuthService;
    private readonly IOidcAuthService _oidcAuthService;
    private readonly LoginAttemptTracker _loginAttemptTracker;
    private readonly ILogger<AccountController> _logger;
    private readonly TimeProvider _timeProvider;

    public AccountController(
        UsersContext usersContext,
        IPasswordService passwordService,
        ITotpService totpService,
        IPlexAuthService plexAuthService,
        IOidcAuthService oidcAuthService,
        LoginAttemptTracker loginAttemptTracker,
        ILogger<AccountController> logger,
        TimeProvider timeProvider)
    {
        _usersContext = usersContext;
        _passwordService = passwordService;
        _totpService = totpService;
        _plexAuthService = plexAuthService;
        _oidcAuthService = oidcAuthService;
        _loginAttemptTracker = loginAttemptTracker;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    [HttpGet]
    public async Task<IActionResult> GetAccountInfo()
    {
        var user = await GetCurrentUser();
        if (user is null)
        {
            return Unauthorized();
        }

        return Ok(new AccountInfoResponse
        {
            Username = user.Username,
            PlexLinked = user.PlexAccountId is not null,
            PlexUsername = user.PlexUsername,
            TwoFactorEnabled = user.TotpEnabled,
            ApiKeyPreview = user.ApiKey[..8] + "...",
            ApiKeyFromEnvironment = ApiKeyConfigProvider.ConfiguredKey is not null
        });
    }

    [HttpPut("password")]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request)
    {
        await UsersContext.Lock.WaitAsync();

        try
        {
            _usersContext.ChangeTracker.Clear();

            if (await IsOidcExclusiveModeActive())
            {
                return this.ProblemResult(StatusCodes.Status403Forbidden, "Password changes are disabled while OIDC exclusive mode is active.");
            }

            User? user = await GetCurrentUser();
            if (user is null)
            {
                return Unauthorized();
            }

            _loginAttemptTracker.ThrowIfLockedOut(user);

            if (!_passwordService.VerifyPassword(request.CurrentPassword, user.PasswordHash))
            {
                return await CredentialFailureAsync(user, "Current password is incorrect");
            }

            DateTimeOffset now = _timeProvider.GetUtcNow();

            user.PasswordHash = _passwordService.HashPassword(request.NewPassword);
            user.UpdatedAt = now;

            await RevokeActiveRefreshTokens(user.Id, now);
            await _usersContext.SaveChangesAsync();
            await ResetAttemptsAfterSuccessAsync(user, secondFactorVerified: false);

            _logger.LogInformation("Password changed for user {Username}", user.Username);

            return Ok(new { Message = "Password changed" });
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    [HttpPut("username")]
    public async Task<IActionResult> ChangeUsername([FromBody] ChangeUsernameRequest request)
    {
        await UsersContext.Lock.WaitAsync();

        try
        {
            _usersContext.ChangeTracker.Clear();

            if (await IsOidcExclusiveModeActive())
            {
                return this.ProblemResult(StatusCodes.Status403Forbidden, "Username changes are disabled while OIDC exclusive mode is active.");
            }

            User? user = await GetCurrentUser();
            if (user is null)
            {
                return Unauthorized();
            }

            _loginAttemptTracker.ThrowIfLockedOut(user);

            if (!_passwordService.VerifyPassword(request.CurrentPassword, user.PasswordHash))
            {
                return await CredentialFailureAsync(user, "Current password is incorrect");
            }

            // Login compares the stored value, so surrounding whitespace would lock the user out
            string newUsername = request.NewUsername.Trim();

            if (newUsername.Length < 3)
            {
                return this.ProblemResult(StatusCodes.Status400BadRequest, "Username must be at least 3 characters");
            }

            if (string.Equals(newUsername, user.Username, StringComparison.Ordinal))
            {
                return this.ProblemResult(StatusCodes.Status400BadRequest, "New username must be different from the current username");
            }

            DateTimeOffset now = _timeProvider.GetUtcNow();
            string previousUsername = user.Username;

            user.Username = newUsername;
            user.UpdatedAt = now;

            await RevokeActiveRefreshTokens(user.Id, now);
            await _usersContext.SaveChangesAsync();
            await ResetAttemptsAfterSuccessAsync(user, secondFactorVerified: false);

            _logger.LogInformation("Username changed from {PreviousUsername} to {Username}",
                previousUsername.SanitizeForLog(), newUsername.SanitizeForLog());

            return Ok(new { Message = "Username changed" });
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    [HttpPost("2fa/regenerate")]
    public async Task<IActionResult> Regenerate2fa([FromBody] Regenerate2faRequest request)
    {
        User user;
        string? failureMessage = null;
        TotpSetupResponse? setup = null;
        IActionResult? failure = null;

        await UsersContext.Lock.WaitAsync();

        try
        {
            _usersContext.ChangeTracker.Clear();

            User? currentUser = await GetCurrentUser(includeRecoveryCodes: true);
            if (currentUser is null)
            {
                return Unauthorized();
            }

            user = currentUser;

            _loginAttemptTracker.ThrowIfLockedOut(user);

            // Verify current credentials
            if (!_passwordService.VerifyPassword(request.Password, user.PasswordHash))
            {
                failureMessage = "Incorrect password";
            }
            else if (!_totpService.VerifySecondFactor(user, request.TotpCode))
            {
                failureMessage = "Invalid authenticator or recovery code";
            }
            else
            {
                setup = TwoFactorSecretRotation.Rotate(_totpService, _usersContext, user, _timeProvider);
                DateTimeOffset now = _timeProvider.GetUtcNow();
                await RevokeActiveRefreshTokens(user.Id, now);

                await _usersContext.SaveChangesAsync();
            }

            if (failureMessage is not null)
            {
                failure = await CredentialFailureAsync(user, failureMessage);
            }
            else
            {
                await ResetAttemptsAfterSuccessAsync(user, secondFactorVerified: true);
            }
        }
        finally
        {
            UsersContext.Lock.Release();
        }

        if (failure is not null)
        {
            return failure;
        }

        _logger.LogInformation("2FA regenerated for user {Username}", user.Username);

        return Ok(setup);
    }

    [HttpPost("2fa/enable")]
    public async Task<IActionResult> Enable2fa([FromBody] Enable2faRequest request)
    {
        await UsersContext.Lock.WaitAsync();

        try
        {
            _usersContext.ChangeTracker.Clear();

            var user = await GetCurrentUser(includeRecoveryCodes: true);
            if (user is null)
            {
                return Unauthorized();
            }

            if (user.TotpEnabled)
            {
                return this.ProblemResult(StatusCodes.Status409Conflict, "2FA is already enabled");
            }

            _loginAttemptTracker.ThrowIfLockedOut(user);

            if (!_passwordService.VerifyPassword(request.Password, user.PasswordHash))
            {
                return await CredentialFailureAsync(user, "Incorrect password");
            }

            TotpSetupResponse setup = TwoFactorSecretRotation.Rotate(_totpService, _usersContext, user, _timeProvider);

            await _usersContext.SaveChangesAsync();
            await ResetAttemptsAfterSuccessAsync(user, secondFactorVerified: false);

            _logger.LogInformation("2FA setup generated for user {Username}", user.Username);

            return Ok(setup);
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    [HttpPost("2fa/enable/verify")]
    public async Task<IActionResult> VerifyEnable2fa([FromBody] VerifyTotpRequest request)
    {
        await UsersContext.Lock.WaitAsync();

        try
        {
            _usersContext.ChangeTracker.Clear();

            var user = await GetCurrentUser();
            if (user is null)
            {
                return Unauthorized();
            }

            if (user.TotpEnabled)
            {
                return this.ProblemResult(StatusCodes.Status409Conflict, "2FA is already enabled");
            }

            if (string.IsNullOrEmpty(user.TotpSecret))
            {
                return this.ProblemResult(StatusCodes.Status400BadRequest, "Generate 2FA setup first");
            }

            if (!_totpService.ValidateCode(user.TotpSecret, request.Code))
            {
                return this.ProblemResult(StatusCodes.Status400BadRequest, "Invalid verification code");
            }

            DateTimeOffset now = _timeProvider.GetUtcNow();
            user.TotpEnabled = true;
            user.UpdatedAt = now;
            await RevokeActiveRefreshTokens(user.Id, now);
            await _usersContext.SaveChangesAsync();

            _logger.LogInformation("2FA enabled for user {Username}", user.Username);

            return Ok(new { Message = "2FA enabled" });
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    [HttpPost("2fa/disable")]
    public async Task<IActionResult> Disable2fa([FromBody] Disable2faRequest request)
    {
        User user;
        string? failureMessage = null;
        IActionResult? failure = null;

        await UsersContext.Lock.WaitAsync();

        try
        {
            _usersContext.ChangeTracker.Clear();

            User? currentUser = await GetCurrentUser(includeRecoveryCodes: true);
            if (currentUser is null)
            {
                return Unauthorized();
            }

            user = currentUser;

            if (!user.TotpEnabled)
            {
                return this.ProblemResult(StatusCodes.Status400BadRequest, "2FA is not enabled");
            }

            _loginAttemptTracker.ThrowIfLockedOut(user);

            if (!_passwordService.VerifyPassword(request.Password, user.PasswordHash))
            {
                failureMessage = "Incorrect password";
            }
            else if (!_totpService.VerifySecondFactor(user, request.TotpCode))
            {
                failureMessage = "Invalid authenticator or recovery code";
            }
            else
            {
                user.TotpEnabled = false;
                user.TotpSecret = string.Empty;
                user.UpdatedAt = _timeProvider.GetUtcNow();

                // Remove all recovery codes
                _usersContext.RecoveryCodes.RemoveRange(user.RecoveryCodes);

                await _usersContext.SaveChangesAsync();
            }

            if (failureMessage is not null)
            {
                failure = await CredentialFailureAsync(user, failureMessage);
            }
            else
            {
                await ResetAttemptsAfterSuccessAsync(user, secondFactorVerified: true);
            }
        }
        finally
        {
            UsersContext.Lock.Release();
        }

        if (failure is not null)
        {
            return failure;
        }

        _logger.LogInformation("2FA disabled for user {Username}", user.Username);

        return Ok(new { Message = "2FA disabled" });
    }

    [HttpGet("api-key")]
    [RequireCurrentPassword]
    public async Task<IActionResult> GetApiKey()
    {
        var user = await GetCurrentUser();
        if (user is null)
        {
            return Unauthorized();
        }

        return Ok(new { apiKey = user.ApiKey });
    }

    [HttpPost("api-key/regenerate")]
    [RequireCurrentPassword]
    public async Task<IActionResult> RegenerateApiKey()
    {
        await UsersContext.Lock.WaitAsync();
        try
        {
            if (ApiKeyConfigProvider.ConfiguredKey is not null)
            {
                return this.ProblemResult(
                    StatusCodes.Status409Conflict,
                    $"Regeneration disabled because the {ConfigurationKeys.ApiKey} environment variable is set");
            }

            User? user = await GetCurrentUserFreshAsync();
            if (user is null)
            {
                return Unauthorized();
            }

            byte[] bytes = new byte[Constants.TokenByteLength];
            using RandomNumberGenerator rng = RandomNumberGenerator.Create();
            rng.GetBytes(bytes);

            user.ApiKey = Convert.ToHexString(bytes).ToLowerInvariant();
            user.UpdatedAt = _timeProvider.GetUtcNow();
            await _usersContext.SaveChangesAsync();

            _logger.LogInformation("API key regenerated for user {Username}", user.Username);

            return Ok(new { apiKey = user.ApiKey });
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    [HttpPost("plex/link")]
    [RequireCurrentPassword]
    public async Task<IActionResult> StartPlexLink()
    {
        if (await IsOidcExclusiveModeActive())
        {
            return this.ProblemResult(StatusCodes.Status403Forbidden, "Plex account management is disabled while OIDC exclusive mode is active.");
        }

        PlexPinResult pin = await _plexAuthService.RequestPin();

        await UsersContext.Lock.WaitAsync();
        try
        {
            if (await IsOidcExclusiveModeActive())
            {
                return this.ProblemResult(StatusCodes.Status403Forbidden, "Plex account management is disabled while OIDC exclusive mode is active.");
            }

            return Ok(new { pinId = pin.PinId, authUrl = pin.AuthUrl });
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    [HttpPost("plex/link/verify")]
    [RequireCurrentPassword]
    public async Task<IActionResult> VerifyPlexLink([FromBody] PlexPinRequest request)
    {
        if (await IsOidcExclusiveModeActive())
        {
            return this.ProblemResult(StatusCodes.Status403Forbidden, "Plex account management is disabled while OIDC exclusive mode is active.");
        }

        PlexPinCheckResult pinResult = await _plexAuthService.CheckPin(request.PinId);

        if (!pinResult.Completed || pinResult.AuthToken is null)
        {
            return Ok(new { completed = false });
        }

        PlexAccountInfo plexAccount = await _plexAuthService.GetAccount(pinResult.AuthToken);

        await UsersContext.Lock.WaitAsync();
        try
        {
            if (await IsOidcExclusiveModeActive())
            {
                return this.ProblemResult(StatusCodes.Status403Forbidden, "Plex account management is disabled while OIDC exclusive mode is active.");
            }

            User? user = await GetCurrentUserFreshAsync();
            if (user is null)
            {
                return Unauthorized();
            }

            user.PlexAccountId = plexAccount.AccountId;
            user.PlexUsername = plexAccount.Username;
            user.PlexEmail = plexAccount.Email;
            user.PlexAuthToken = pinResult.AuthToken;
            user.UpdatedAt = _timeProvider.GetUtcNow();
            await _usersContext.SaveChangesAsync();

            _logger.LogInformation("Plex account linked for user {Username}: {PlexUsername}",
                user.Username, plexAccount.Username);

            return Ok(new { completed = true, plexUsername = plexAccount.Username });
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    [HttpDelete("plex/link")]
    [RequireCurrentPassword]
    public async Task<IActionResult> UnlinkPlex()
    {
        await UsersContext.Lock.WaitAsync();
        try
        {
            if (await IsOidcExclusiveModeActive())
            {
                return this.ProblemResult(StatusCodes.Status403Forbidden, "Plex account management is disabled while OIDC exclusive mode is active.");
            }

            User? user = await GetCurrentUserFreshAsync();
            if (user is null)
            {
                return Unauthorized();
            }

            DateTimeOffset now = _timeProvider.GetUtcNow();
            user.PlexAccountId = null;
            user.PlexUsername = null;
            user.PlexEmail = null;
            user.PlexAuthToken = null;
            user.UpdatedAt = now;
            await RevokeActiveRefreshTokens(user.Id, now);
            await _usersContext.SaveChangesAsync();

            _logger.LogInformation("Plex account unlinked for user {Username}", user.Username);

            return Ok(new { Message = "Plex account unlinked" });
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    [HttpGet("oidc")]
    public async Task<IActionResult> GetOidcConfig()
    {
        User? user = await GetCurrentUser();
        if (user is null)
        {
            return Unauthorized();
        }

        return Ok(OidcConfigResponse.From(user.Oidc));
    }

    [HttpPut("oidc")]
    [RequireCurrentPassword]
    public async Task<IActionResult> UpdateOidcConfig([FromBody] UpdateOidcConfigRequest request)
    {
        await UsersContext.Lock.WaitAsync();

        try
        {
            User? user = await GetCurrentUserFreshAsync();
            if (user is null)
            {
                return Unauthorized();
            }

            bool wasEnabled = user.Oidc.Enabled;
            request.ApplyTo(user.Oidc);
            user.Oidc.Validate();
            DateTimeOffset now = _timeProvider.GetUtcNow();
            user.UpdatedAt = now;
            if (wasEnabled && !user.Oidc.Enabled)
            {
                await RevokeActiveRefreshTokens(user.Id, now);
            }
            await _usersContext.SaveChangesAsync();

            return Ok(new { Message = "OIDC configuration updated" });
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    [HttpPost("oidc/link")]
    [RequireCurrentPassword]
    public async Task<IActionResult> StartOidcLink()
    {
        User? user = await GetCurrentUser();
        if (user is null)
        {
            return Unauthorized();
        }

        if (user.Oidc is not { Enabled: true })
        {
            return this.ProblemResult(StatusCodes.Status400BadRequest, "OIDC is not enabled");
        }

        string redirectUri = GetOidcLinkCallbackUrl(user.Oidc.RedirectUrl);
        _logger.LogDebug("OIDC link start: using redirect URI {RedirectUri}", redirectUri);

        OidcAuthorizationResult result;
        try
        {
            result = await _oidcAuthService.StartAuthorization(redirectUri, user.Id.ToString());
        }
        catch (InvalidOperationException ex)
        {
            throw new RateLimitException(ex.Message, ex);
        }

        await UsersContext.Lock.WaitAsync();
        try
        {
            User? current = await GetCurrentUserFreshAsync();
            if (current is null)
            {
                return Unauthorized();
            }

            if (current.Oidc is not { Enabled: true })
            {
                return this.ProblemResult(StatusCodes.Status400BadRequest, "OIDC is not enabled");
            }

            return Ok(new OidcStartResponse { AuthorizationUrl = result.AuthorizationUrl });
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    /// <remarks>
    /// This endpoint must be [AllowAnonymous] because the IdP redirects the user's browser here
    /// without a Bearer token. Security is ensured by validating that the OIDC flow was initiated
    /// by an authenticated user (InitiatorUserId stored in the flow state during StartOidcLink).
    /// </remarks>
    [AllowAnonymous]
    [HttpGet("oidc/link/callback")]
    public async Task<IActionResult> OidcLinkCallback(
        [FromQuery] string? code,
        [FromQuery] string? state,
        [FromQuery] string? error)
    {
        var basePath = HttpContext.Request.GetSafeBasePath();

        if (!string.IsNullOrEmpty(error) || string.IsNullOrEmpty(code) || string.IsNullOrEmpty(state))
        {
            return Redirect($"{basePath}/settings/account?oidc_link_error=failed");
        }

        // Fetch any user to get the configured redirect URL for the OIDC callback
        OidcConfig? oidcConfig = (await _usersContext.Users.AsNoTracking().FirstOrDefaultAsync())?.Oidc;
        string? issuerUrl = oidcConfig?.IssuerUrl;
        string? clientId = oidcConfig?.ClientId;
        string redirectUri = GetOidcLinkCallbackUrl(oidcConfig?.RedirectUrl);
        _logger.LogDebug("OIDC link callback: using redirect URI {RedirectUri}", redirectUri);
        OidcCallbackResult result = await _oidcAuthService.HandleCallback(code, state, redirectUri);

        if (!result.Success || string.IsNullOrEmpty(result.Subject))
        {
            _logger.LogWarning("OIDC link callback failed: {Error}", result.Error);
            return Redirect($"{basePath}/settings/account?oidc_link_error=failed");
        }

        // Verify the flow was initiated by an authenticated user
        if (string.IsNullOrEmpty(result.InitiatorUserId) ||
            !Guid.TryParse(result.InitiatorUserId, out var initiatorId))
        {
            _logger.LogWarning("OIDC link callback missing initiator user ID");
            return Redirect($"{basePath}/settings/account?oidc_link_error=failed");
        }

        // Save the authorized subject to the user's OIDC config
        await UsersContext.Lock.WaitAsync();
        try
        {
            _usersContext.ChangeTracker.Clear();
            User? user = await _usersContext.Users.FirstOrDefaultAsync(u => u.Id == initiatorId);

            if (user is null)
            {
                _logger.LogWarning("OIDC link callback initiator user not found: {UserId}", result.InitiatorUserId);
                return Redirect($"{basePath}/settings/account?oidc_link_error=failed");
            }

            if (!OidcSettingsMatcher.Matches(issuerUrl, clientId, user.Oidc))
            {
                _logger.LogWarning("OIDC link rejected because settings changed during authentication");
                return Redirect($"{basePath}/settings/account?oidc_link_error=failed");
            }

            if (user.Oidc is not { Enabled: true })
            {
                _logger.LogWarning("OIDC link callback rejected because OIDC is disabled");
                return Redirect($"{basePath}/settings/account?oidc_link_error=failed");
            }

            user.Oidc.AuthorizedSubject = result.Subject;
            user.UpdatedAt = _timeProvider.GetUtcNow();
            await _usersContext.SaveChangesAsync();

            _logger.LogInformation("OIDC account linked with subject: {Subject} by user: {Username}",
                result.Subject, user.Username);

            return Redirect($"{basePath}/settings/account?oidc_link=success");
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    [HttpDelete("oidc/link")]
    [RequireCurrentPassword]
    public async Task<IActionResult> UnlinkOidc()
    {
        await UsersContext.Lock.WaitAsync();
        try
        {
            User? user = await GetCurrentUserFreshAsync();
            if (user is null)
            {
                return Unauthorized();
            }

            DateTimeOffset now = _timeProvider.GetUtcNow();
            user.Oidc.AuthorizedSubject = string.Empty;
            user.Oidc.ExclusiveMode = false;
            user.UpdatedAt = now;
            await RevokeActiveRefreshTokens(user.Id, now);
            await _usersContext.SaveChangesAsync();

            _logger.LogInformation("OIDC account unlinked for user {Username}", user.Username);

            return Ok(new { Message = "OIDC account unlinked" });
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    private const int MaxFeatureIdsPerRequest = 100;
    private const int MaxFeatureIdLength = 64;

    /// <summary>
    /// Records that the current user has seen the given features, used to drive the "NEW" feature badges in the UI.
    /// Recording is idempotent: unknown ids are stamped with the current time, already-seen ids keep their original timestamp.
    /// </summary>
    /// <param name="request">The feature ids the user has been exposed to.</param>
    /// <returns>
    /// The user's account creation timestamp and the full map of feature id to first-seen timestamp.
    /// </returns>
    [HttpPost("feature-views")]
    public async Task<IActionResult> RecordFeatureViews([FromBody] RecordFeatureViewsRequest request)
    {
        if (request.FeatureIds.Count > MaxFeatureIdsPerRequest)
        {
            return this.ProblemResult(StatusCodes.Status400BadRequest, $"featureIds exceeds the maximum allowed ({MaxFeatureIdsPerRequest}).");
        }

        await UsersContext.Lock.WaitAsync();
        try
        {
            _usersContext.ChangeTracker.Clear();

            var user = await GetCurrentUser();
            if (user is null)
            {
                return Unauthorized();
            }

            var existing = await _usersContext.UserFeatureViews
                .Where(v => v.UserId == user.Id)
                .ToListAsync();

            var existingIds = existing
                .Select(v => v.FeatureId)
                .ToHashSet();

            DateTimeOffset now = _timeProvider.GetUtcNow();

            foreach (var featureId in request.FeatureIds.Distinct())
            {
                if (string.IsNullOrWhiteSpace(featureId) ||
                    featureId.Length > MaxFeatureIdLength ||
                    existingIds.Contains(featureId))
                {
                    continue;
                }

                var view = new UserFeatureView
                {
                    Id = Guid.NewGuid(),
                    UserId = user.Id,
                    FeatureId = featureId,
                    FirstSeenAt = now
                };

                _usersContext.UserFeatureViews.Add(view);
                existing.Add(view);
            }

            await _usersContext.SaveChangesAsync();

            return Ok(new FeatureViewsResponse
            {
                CreatedAt = user.CreatedAt,
                Views = existing.ToDictionary(v => v.FeatureId, v => v.FirstSeenAt)
            });
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    private async Task<IActionResult> CredentialFailureAsync(User user, string detail)
    {
        int retryAfterSeconds = await _loginAttemptTracker.IncrementFailedAttempts(user.Id);
        return this.ProblemResult(
            StatusCodes.Status400BadRequest,
            detail,
            extensions: new Dictionary<string, object?> { ["retryAfterSeconds"] = retryAfterSeconds });
    }

    private async Task ResetAttemptsAfterSuccessAsync(User user, bool secondFactorVerified)
    {
        // Password-only confirmation leaves a 2FA-enabled login incomplete.
        if (secondFactorVerified || !user.TotpEnabled)
        {
            await _loginAttemptTracker.ResetFailedAttempts(user.Id);
        }
    }

    private string GetOidcLinkCallbackUrl(string? redirectUrl = null)
    {
        var baseUrl = string.IsNullOrEmpty(redirectUrl)
            ? HttpContext.GetExternalBaseUrl()
            : redirectUrl.TrimEnd('/');
        return $"{baseUrl}/api/account/oidc/link/callback";
    }

    /// <summary>
    /// Revokes every active refresh token so sessions opened before a credential change cannot be reused.
    /// </summary>
    private async Task RevokeActiveRefreshTokens(Guid userId, DateTimeOffset now)
    {
        List<RefreshToken> activeTokens = await _usersContext.RefreshTokens
            .Where(r => r.UserId == userId && r.RevokedAt == null)
            .ToListAsync();

        foreach (RefreshToken token in activeTokens)
        {
            token.RevokedAt = now;
        }
    }

    private async Task<bool> IsOidcExclusiveModeActive()
    {
        var user = await _usersContext.Users.AsNoTracking().FirstOrDefaultAsync();
        if (user is not { SetupCompleted: true })
        {
            return false;
        }

        var oidc = user.Oidc;
        return oidc is { Enabled: true, ExclusiveMode: true };
    }

    private async Task<User?> GetCurrentUserFreshAsync()
    {
        // The RequireCurrentPassword filter may have tracked the user before this action took the lock.
        _usersContext.ChangeTracker.Clear();
        return await GetCurrentUser();
    }

    private async Task<User?> GetCurrentUser(bool includeRecoveryCodes = false)
    {
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (userIdClaim is null || !Guid.TryParse(userIdClaim, out var userId))
        {
            return null;
        }

        var query = _usersContext.Users.AsQueryable();

        if (includeRecoveryCodes)
        {
            query = query.Include(u => u.RecoveryCodes);
        }

        return await query.FirstOrDefaultAsync(u => u.Id == userId);
    }
}
