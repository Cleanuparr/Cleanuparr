using System.Security.Cryptography;
using Cleanuparr.Api.Auth;
using Cleanuparr.Api.Extensions;
using Cleanuparr.Api.Features.Auth.Contracts.Requests;
using Cleanuparr.Api.Features.Auth.Contracts.Responses;
using Cleanuparr.Api.Filters;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.Auth;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Auth;
using Cleanuparr.Shared.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Cleanuparr.Api.Features.Auth.Controllers;

[ApiController]
[Route("api/auth")]
[AllowAnonymous]
[NoCache]
public sealed class AuthController : ControllerBase
{
    private const string SetupTokenHeader = "X-Setup-Token";

    private readonly UsersContext _usersContext;
    private readonly DataContext _dataContext;
    private readonly IJwtService _jwtService;
    private readonly IPasswordService _passwordService;
    private readonly ITotpService _totpService;
    private readonly IPlexAuthService _plexAuthService;
    private readonly IOidcAuthService _oidcAuthService;
    private readonly LoginAttemptTracker _loginAttemptTracker;
    private readonly ILogger<AuthController> _logger;
    private readonly IWebHostEnvironment _environment;
    private readonly TimeProvider _timeProvider;

    public AuthController(
        UsersContext usersContext,
        DataContext dataContext,
        IJwtService jwtService,
        IPasswordService passwordService,
        ITotpService totpService,
        IPlexAuthService plexAuthService,
        IOidcAuthService oidcAuthService,
        LoginAttemptTracker loginAttemptTracker,
        ILogger<AuthController> logger,
        IWebHostEnvironment environment,
        TimeProvider timeProvider)
    {
        _usersContext = usersContext;
        _dataContext = dataContext;
        _jwtService = jwtService;
        _passwordService = passwordService;
        _totpService = totpService;
        _plexAuthService = plexAuthService;
        _oidcAuthService = oidcAuthService;
        _loginAttemptTracker = loginAttemptTracker;
        _logger = logger;
        _environment = environment;
        _timeProvider = timeProvider;
    }

    [HttpGet("status")]
    public async Task<IActionResult> GetStatus()
    {
        var user = await _usersContext.Users.AsNoTracking().FirstOrDefaultAsync();

        var authBypass = false;
        var generalConfig = await _dataContext.GeneralConfigs.AsNoTracking().FirstOrDefaultAsync();
        if (generalConfig is { Auth.DisableAuthForLocalAddresses: true })
        {
            var clientIp = TrustedNetworkAuthenticationHandler.ResolveClientIp(HttpContext);
            bool isOtherSite = Request.GetOtherSite(_environment.IsDevelopment()) is not null;
            if (clientIp is not null && !isOtherSite)
            {
                authBypass = TrustedNetworkAuthenticationHandler.IsTrustedAddress(
                    clientIp, generalConfig.Auth.TrustedNetworks);
            }
        }

        var oidcConfig = user?.Oidc;
        var oidcEnabled = oidcConfig is { Enabled: true } &&
                          !string.IsNullOrEmpty(oidcConfig.IssuerUrl) &&
                          !string.IsNullOrEmpty(oidcConfig.ClientId);

        var oidcExclusiveMode = oidcEnabled && oidcConfig!.ExclusiveMode;

        return Ok(new AuthStatusResponse
        {
            SetupCompleted = user is { SetupCompleted: true },
            PlexLinked = user?.PlexAccountId is not null,
            AuthBypassActive = authBypass,
            OidcEnabled = oidcEnabled,
            OidcProviderName = oidcEnabled ? oidcConfig!.ProviderName : string.Empty,
            OidcExclusiveMode = oidcExclusiveMode
        });
    }

    [HttpPost("setup/account")]
    public async Task<IActionResult> CreateAccount([FromBody] CreateAccountRequest request)
    {
        await UsersContext.Lock.WaitAsync();
        try
        {
            _usersContext.ChangeTracker.Clear();

            var existingUser = await _usersContext.Users.FirstOrDefaultAsync();
            if (existingUser is not null)
            {
                return await RenewSetupToken(existingUser, request);
            }

            var user = new User
            {
                Id = Guid.NewGuid(),
                Username = request.Username,
                PasswordHash = _passwordService.HashPassword(request.Password),
                TotpSecret = string.Empty,
                TotpEnabled = false,
                ApiKey = ApiKeyConfigProvider.ConfiguredKey ?? GenerateApiKey(),
                SetupCompleted = false,
                CreatedAt = _timeProvider.GetUtcNow(),
                UpdatedAt = _timeProvider.GetUtcNow()
            };

            _usersContext.Users.Add(user);
            await _usersContext.SaveChangesAsync();

            _logger.LogInformation("Admin account created for user {Username}", request.Username.SanitizeForLog());

            return Created("", new SetupAccountResponse
            {
                UserId = user.Id,
                SetupToken = _jwtService.GenerateSetupToken(user.Id)
            });
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    [HttpPost("setup/2fa/generate")]
    public async Task<IActionResult> GenerateTotpSetup([FromHeader(Name = SetupTokenHeader)] string? setupToken)
    {
        await UsersContext.Lock.WaitAsync();
        try
        {
            _usersContext.ChangeTracker.Clear();

            var user = await _usersContext.Users
                .Include(u => u.RecoveryCodes)
                .FirstOrDefaultAsync();

            if (user is null)
            {
                return this.ProblemResult(StatusCodes.Status400BadRequest, "Create an account first");
            }

            if (user.SetupCompleted)
            {
                return this.ProblemResult(StatusCodes.Status409Conflict, "Setup already completed. Use account settings to manage 2FA.");
            }

            IActionResult? tokenFailure = ValidateSetupToken(user, setupToken);
            if (tokenFailure is not null)
            {
                return tokenFailure;
            }

            // Secret is finalized on verify
            TotpSetupResponse setup = TwoFactorSecretRotation.Rotate(_totpService, _usersContext, user, _timeProvider);
            user.TotpEnabled = false;

            await _usersContext.SaveChangesAsync();

            return Ok(setup);
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    [HttpPost("setup/2fa/verify")]
    public async Task<IActionResult> VerifyTotpSetup(
        [FromBody] VerifyTotpRequest request,
        [FromHeader(Name = SetupTokenHeader)] string? setupToken)
    {
        await UsersContext.Lock.WaitAsync();
        try
        {
            _usersContext.ChangeTracker.Clear();

            var user = await _usersContext.Users.FirstOrDefaultAsync();
            if (user is null)
            {
                return this.ProblemResult(StatusCodes.Status400BadRequest, "Create an account first");
            }

            if (user.SetupCompleted)
            {
                return this.ProblemResult(StatusCodes.Status409Conflict, "Setup already completed. Use account settings to manage 2FA.");
            }

            IActionResult? tokenFailure = ValidateSetupToken(user, setupToken);
            if (tokenFailure is not null)
            {
                return tokenFailure;
            }

            if (string.IsNullOrEmpty(user.TotpSecret))
            {
                return this.ProblemResult(StatusCodes.Status400BadRequest, "Generate 2FA setup first");
            }

            if (!_totpService.ValidateCode(user.TotpSecret, request.Code))
            {
                return this.ProblemResult(StatusCodes.Status401Unauthorized, "Invalid verification code");
            }

            user.TotpEnabled = true;
            user.UpdatedAt = _timeProvider.GetUtcNow();
            await _usersContext.SaveChangesAsync();

            _logger.LogInformation("2FA enabled for user {Username}", user.Username);

            return Ok(new { Message = "2FA verified and enabled" });
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    [HttpPost("setup/complete")]
    public async Task<IActionResult> CompleteSetup()
    {
        // No setup token here: the documented scripted setup calls this without one
        await UsersContext.Lock.WaitAsync();
        try
        {
            _usersContext.ChangeTracker.Clear();

            var user = await _usersContext.Users.FirstOrDefaultAsync();
            if (user is null)
            {
                return this.ProblemResult(StatusCodes.Status400BadRequest, "Create an account first");
            }

            if (user.SetupCompleted)
            {
                return this.ProblemResult(StatusCodes.Status409Conflict, "Setup already completed");
            }

            user.SetupCompleted = true;
            user.UpdatedAt = _timeProvider.GetUtcNow();
            await _usersContext.SaveChangesAsync();

            _logger.LogInformation("Setup completed for user {Username}", user.Username);

            return Ok(new { Message = "Setup complete" });
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest request)
    {
        if (await IsOidcExclusiveModeActive())
        {
            return this.ProblemResult(StatusCodes.Status403Forbidden, "Login with credentials is disabled. Use OIDC to sign in.");
        }

        var user = await _usersContext.Users.AsNoTracking().FirstOrDefaultAsync();

        // Always verify the submitted password to prevent timing-based username enumeration
        var userHasPassword = user?.PasswordHash is not null;
        var verifiedHash = user?.PasswordHash ?? _passwordService.DummyHash;
        var passwordValid = _passwordService.VerifyPassword(request.Password, verifiedHash) && userHasPassword;

        if (user is null || !user.SetupCompleted)
        {
            return this.ProblemResult(StatusCodes.Status401Unauthorized, "Invalid credentials");
        }

        await UsersContext.Lock.WaitAsync();

        try
        {
            _usersContext.ChangeTracker.Clear();

            if (await IsOidcExclusiveModeActive())
            {
                return this.ProblemResult(StatusCodes.Status403Forbidden, "Login with credentials is disabled. Use OIDC to sign in.");
            }

            User? current = await _usersContext.Users.FirstOrDefaultAsync(u => u.Id == user.Id);
            if (current is null)
            {
                return this.ProblemResult(StatusCodes.Status401Unauthorized, "Invalid credentials");
            }

            // Check lockout
            if (_loginAttemptTracker.GetLockoutSecondsRemaining(current) is { } remaining)
            {
                throw new RateLimitException("Account is locked", remaining);
            }

            bool credentialsValid = passwordValid
                && current.SetupCompleted
                && string.Equals(current.Username, request.Username, StringComparison.OrdinalIgnoreCase)
                && string.Equals(current.PasswordHash, verifiedHash, StringComparison.Ordinal);

            if (!credentialsValid)
            {
                int retryAfterSeconds = await _loginAttemptTracker.IncrementFailedAttempts(current.Id);
                return this.ProblemResult(StatusCodes.Status401Unauthorized, "Invalid credentials",
                    extensions: new Dictionary<string, object?> { ["retryAfterSeconds"] = retryAfterSeconds });
            }

            // If 2FA is not enabled, issue tokens directly
            if (!current.TotpEnabled)
            {
                await _loginAttemptTracker.ResetFailedAttempts(current.Id);

                var tokenResponse = await GenerateTokenResponse(current);

                _logger.LogInformation("User {Username} logged in (2FA disabled)", current.Username);

                return Ok(new LoginResponse
                {
                    RequiresTwoFactor = false,
                    Tokens = tokenResponse
                });
            }

            // Password valid - require 2FA
            var loginToken = _jwtService.GenerateLoginToken(current.Id);

            return Ok(new LoginResponse
            {
                RequiresTwoFactor = true,
                LoginToken = loginToken
            });
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    [HttpPost("login/2fa")]
    public async Task<IActionResult> VerifyTwoFactor([FromBody] TwoFactorRequest request)
    {
        if (await IsOidcExclusiveModeActive())
        {
            return this.ProblemResult(StatusCodes.Status403Forbidden, "Login with credentials is disabled. Use OIDC to sign in.");
        }

        var userId = _jwtService.ValidateLoginToken(request.LoginToken);
        if (userId is null)
        {
            return this.ProblemResult(StatusCodes.Status401Unauthorized, "Invalid or expired login token");
        }

        await UsersContext.Lock.WaitAsync();

        try
        {
            _usersContext.ChangeTracker.Clear();

            if (await IsOidcExclusiveModeActive())
            {
                return this.ProblemResult(StatusCodes.Status403Forbidden, "Login with credentials is disabled. Use OIDC to sign in.");
            }

            var user = await _usersContext.Users
                .Include(u => u.RecoveryCodes)
                .FirstOrDefaultAsync(u => u.Id == userId.Value);

            if (user is null)
            {
                return this.ProblemResult(StatusCodes.Status401Unauthorized, "Invalid login token");
            }

            if (_loginAttemptTracker.GetLockoutSecondsRemaining(user) is { } remaining)
            {
                throw new RateLimitException("Account is locked", remaining);
            }

            bool codeValid;

            if (request.IsRecoveryCode)
            {
                codeValid = await TryUseRecoveryCode(user, request.Code);
            }
            else
            {
                codeValid = _totpService.TryUseCode(user.TotpSecret, request.Code);
            }

            if (!codeValid)
            {
                int retryAfterSeconds = await _loginAttemptTracker.IncrementFailedAttempts(user.Id);
                return this.ProblemResult(StatusCodes.Status401Unauthorized, "Invalid verification code",
                    extensions: new Dictionary<string, object?> { ["retryAfterSeconds"] = retryAfterSeconds });
            }

            await _loginAttemptTracker.ResetFailedAttempts(user.Id);

            return Ok(await GenerateTokenResponse(user));
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    [HttpPost("refresh")]
    public async Task<IActionResult> RefreshToken([FromBody] RefreshTokenRequest request)
    {
        await UsersContext.Lock.WaitAsync();
        try
        {
            _usersContext.ChangeTracker.Clear();

            var tokenHash = HashRefreshToken(request.RefreshToken);

            var storedToken = await _usersContext.RefreshTokens
                .Include(r => r.User)
                .FirstOrDefaultAsync(r => r.TokenHash == tokenHash && r.RevokedAt == null);

            if (storedToken is null || storedToken.ExpiresAt < _timeProvider.GetUtcNow())
            {
                return this.ProblemResult(StatusCodes.Status401Unauthorized, "Invalid or expired refresh token");
            }

            Guid sessionId = storedToken.SessionId ?? Guid.NewGuid();
            storedToken.SessionId = sessionId;

            // Revoke the old token (rotation)
            storedToken.RevokedAt = _timeProvider.GetUtcNow();

            // Generate new tokens
            TokenResponse response = await GenerateTokenResponse(storedToken.User, sessionId);
            await _usersContext.SaveChangesAsync();

            return Ok(response);
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout([FromBody] RefreshTokenRequest request)
    {
        await UsersContext.Lock.WaitAsync();
        try
        {
            _usersContext.ChangeTracker.Clear();

            var tokenHash = HashRefreshToken(request.RefreshToken);

            var storedToken = await _usersContext.RefreshTokens
                .FirstOrDefaultAsync(r => r.TokenHash == tokenHash);

            if (storedToken is not null)
            {
                DateTimeOffset now = _timeProvider.GetUtcNow();

                if (storedToken.RevokedAt is null)
                {
                    storedToken.RevokedAt = now;
                    await _usersContext.SaveChangesAsync();
                }
                else if (storedToken.ExpiresAt >= now && storedToken.SessionId is Guid sessionId)
                {
                    List<RefreshToken> activeTokens = await _usersContext.RefreshTokens
                        .Where(r => r.UserId == storedToken.UserId &&
                                    r.SessionId == sessionId &&
                                    r.RevokedAt == null)
                        .ToListAsync();

                    foreach (RefreshToken token in activeTokens)
                    {
                        token.RevokedAt = now;
                    }

                    await _usersContext.SaveChangesAsync();
                }
            }

            return Ok(new { Message = "Logged out" });
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    [HttpPost("setup/plex/pin")]
    public async Task<IActionResult> RequestSetupPlexPin([FromHeader(Name = SetupTokenHeader)] string? setupToken)
    {
        var user = await _usersContext.Users.AsNoTracking().FirstOrDefaultAsync();
        if (user is null)
        {
            return this.ProblemResult(StatusCodes.Status400BadRequest, "Create an account first");
        }

        if (user.SetupCompleted)
        {
            return this.ProblemResult(StatusCodes.Status409Conflict, "Setup already completed. Use account settings to manage Plex.");
        }

        IActionResult? tokenFailure = ValidateSetupToken(user, setupToken);
        if (tokenFailure is not null)
        {
            return tokenFailure;
        }

        var pin = await _plexAuthService.RequestPin();

        return Ok(new PlexPinStatusResponse
        {
            PinId = pin.PinId,
            AuthUrl = pin.AuthUrl
        });
    }

    [HttpPost("setup/plex/verify")]
    public async Task<IActionResult> VerifySetupPlexLink(
        [FromBody] PlexPinRequest request,
        [FromHeader(Name = SetupTokenHeader)] string? setupToken)
    {
        User? pendingUser = await _usersContext.Users.AsNoTracking().FirstOrDefaultAsync();
        if (pendingUser is null)
        {
            return this.ProblemResult(StatusCodes.Status400BadRequest, "Create an account first");
        }

        if (pendingUser.SetupCompleted)
        {
            return this.ProblemResult(StatusCodes.Status409Conflict, "Setup already completed. Use account settings to manage Plex.");
        }

        IActionResult? tokenFailure = ValidateSetupToken(pendingUser, setupToken);
        if (tokenFailure is not null)
        {
            return tokenFailure;
        }

        var pinResult = await _plexAuthService.CheckPin(request.PinId);

        if (!pinResult.Completed || pinResult.AuthToken is null)
        {
            return Ok(new PlexVerifyResponse { Completed = false });
        }

        var plexAccount = await _plexAuthService.GetAccount(pinResult.AuthToken);

        await UsersContext.Lock.WaitAsync();
        try
        {
            _usersContext.ChangeTracker.Clear();

            var user = await _usersContext.Users.FirstOrDefaultAsync();
            if (user is null)
            {
                return this.ProblemResult(StatusCodes.Status400BadRequest, "Create an account first");
            }

            if (user.SetupCompleted)
            {
                return this.ProblemResult(StatusCodes.Status409Conflict, "Setup already completed. Use account settings to manage Plex.");
            }

            user.PlexAccountId = plexAccount.AccountId;
            user.PlexUsername = plexAccount.Username;
            user.PlexEmail = plexAccount.Email;
            user.PlexAuthToken = pinResult.AuthToken;
            user.UpdatedAt = _timeProvider.GetUtcNow();
            await _usersContext.SaveChangesAsync();

            _logger.LogInformation("Plex account linked during setup for user {Username}: {PlexUsername}",
                user.Username, plexAccount.Username);

            return Ok(new PlexVerifyResponse { Completed = true });
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    [HttpPost("login/plex/pin")]
    public async Task<IActionResult> RequestPlexPin()
    {
        if (await IsOidcExclusiveModeActive())
        {
            return this.ProblemResult(StatusCodes.Status403Forbidden, "Plex login is disabled. Use OIDC to sign in.");
        }

        var user = await _usersContext.Users.AsNoTracking().FirstOrDefaultAsync();
        if (user is null || !user.SetupCompleted || user.PlexAccountId is null)
        {
            return this.ProblemResult(StatusCodes.Status400BadRequest, "Plex login is not available");
        }

        string baseUrl = HttpContext.GetExternalBaseUrl();
        if (_environment.IsDevelopment())
        {
            string origin = Request.Headers.Origin.ToString();
            if (!string.IsNullOrEmpty(origin))
            {
                baseUrl = $"{origin}{Request.GetSafeBasePath()}";
            }
        }
        string forwardUrl = $"{baseUrl}/auth/plex/callback";
        PlexPinResult pin = await _plexAuthService.RequestPin(forwardUrl);

        return Ok(new PlexLoginPinResponse
        {
            PinId = pin.PinId,
            AuthUrl = pin.AuthUrl,
            PinToken = _jwtService.GeneratePlexPinToken(pin.PinId)
        });
    }

    [HttpPost("login/plex/verify")]
    public async Task<IActionResult> VerifyPlexLogin([FromBody] PlexLoginVerifyRequest request)
    {
        if (await IsOidcExclusiveModeActive())
        {
            return this.ProblemResult(StatusCodes.Status403Forbidden, "Plex login is disabled. Use OIDC to sign in.");
        }

        int? tokenPinId = string.IsNullOrWhiteSpace(request.PinToken)
            ? null
            : _jwtService.ValidatePlexPinToken(request.PinToken);
        if (tokenPinId is null || tokenPinId.Value != request.PinId)
        {
            return this.ProblemResult(StatusCodes.Status401Unauthorized, "Plex login expired. Start again.");
        }

        User? user = await _usersContext.Users.AsNoTracking().FirstOrDefaultAsync();
        if (user is null || !user.SetupCompleted || user.PlexAccountId is null)
        {
            return this.ProblemResult(StatusCodes.Status400BadRequest, "Plex login is not available");
        }

        PlexPinCheckResult pinResult = await _plexAuthService.CheckPin(request.PinId);

        if (!pinResult.Completed || pinResult.AuthToken is null)
        {
            return Ok(new PlexVerifyResponse { Completed = false });
        }

        PlexAccountInfo plexAccount = await _plexAuthService.GetAccount(pinResult.AuthToken);

        await UsersContext.Lock.WaitAsync();
        try
        {
            _usersContext.ChangeTracker.Clear();

            if (await IsOidcExclusiveModeActive())
            {
                return this.ProblemResult(StatusCodes.Status403Forbidden, "Plex login is disabled. Use OIDC to sign in.");
            }

            User? current = await _usersContext.Users.FirstOrDefaultAsync();
            if (current is null || !current.SetupCompleted || current.PlexAccountId is null)
            {
                return this.ProblemResult(StatusCodes.Status400BadRequest, "Plex login is not available");
            }

            // Verify the Plex account matches the linked one
            if (plexAccount.AccountId != current.PlexAccountId)
            {
                return this.ProblemResult(StatusCodes.Status401Unauthorized, "Plex account does not match the linked account");
            }

            // Plex OAuth acts as a trusted identity provider — the user explicitly linked their
            // Plex account during setup or via account settings (both require authentication).
            // Since Plex login verifies the exact same Plex account ID that was linked,
            // 2FA is not required for Plex login.
            _logger.LogInformation("User {Username} logged in via Plex", current.Username);

            TokenResponse tokenResponse = await GenerateTokenResponse(current);

            return Ok(new PlexVerifyResponse
            {
                Completed = true,
                Tokens = tokenResponse
            });
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    [HttpPost("oidc/start")]
    public async Task<IActionResult> StartOidc()
    {
        var user = await _usersContext.Users.AsNoTracking().FirstOrDefaultAsync();
        var oidcConfig = user?.Oidc;

        if (oidcConfig is not { Enabled: true } ||
            string.IsNullOrEmpty(oidcConfig.IssuerUrl) ||
            string.IsNullOrEmpty(oidcConfig.ClientId))
        {
            return this.ProblemResult(StatusCodes.Status400BadRequest, "OIDC is not enabled or not configured");
        }

        var redirectUri = GetOidcCallbackUrl(oidcConfig.RedirectUrl);
        _logger.LogDebug("OIDC login start: using redirect URI {RedirectUri}", redirectUri);

        try
        {
            var result = await _oidcAuthService.StartAuthorization(redirectUri);
            return Ok(new OidcStartResponse { AuthorizationUrl = result.AuthorizationUrl });
        }
        catch (InvalidOperationException ex)
        {
            throw new RateLimitException(ex.Message, ex);
        }
    }

    [HttpGet("oidc/callback")]
    public async Task<IActionResult> OidcCallback(
        [FromQuery] string? code,
        [FromQuery] string? state,
        [FromQuery] string? error)
    {
        var basePath = HttpContext.Request.GetSafeBasePath();

        // Handle IdP error responses
        if (!string.IsNullOrEmpty(error))
        {
            _logger.LogWarning("OIDC callback received error: {Error}", error);
            return Redirect($"{basePath}/auth/login?oidc_error=provider_error");
        }

        if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(state))
        {
            return Redirect($"{basePath}/auth/login?oidc_error=invalid_request");
        }

        // Load the user early for the OIDC settings and redirect URL
        User? user = await _usersContext.Users.AsNoTracking().FirstOrDefaultAsync(u => u.SetupCompleted);
        if (user is null)
        {
            return Redirect($"{basePath}/auth/login?oidc_error=no_account");
        }

        if (user.Oidc is not { Enabled: true })
        {
            _logger.LogWarning("OIDC login callback rejected because OIDC is disabled");
            return Redirect($"{basePath}/auth/login?oidc_error=unauthorized");
        }

        string issuerUrl = user.Oidc.IssuerUrl;
        string clientId = user.Oidc.ClientId;
        string redirectUri = GetOidcCallbackUrl(user.Oidc.RedirectUrl);
        _logger.LogDebug("OIDC login callback: using redirect URI {RedirectUri}", redirectUri);
        OidcCallbackResult result = await _oidcAuthService.HandleCallback(code, state, redirectUri);

        if (!result.Success)
        {
            _logger.LogWarning("OIDC callback failed: {Error}", result.Error);
            return Redirect($"{basePath}/auth/login?oidc_error=authentication_failed");
        }

        await UsersContext.Lock.WaitAsync();
        try
        {
            _usersContext.ChangeTracker.Clear();
            User? current = await _usersContext.Users.FirstOrDefaultAsync(u => u.SetupCompleted);
            if (current is null)
            {
                return Redirect($"{basePath}/auth/login?oidc_error=no_account");
            }

            if (!OidcSettingsMatcher.Matches(issuerUrl, clientId, current.Oidc))
            {
                _logger.LogWarning("OIDC login rejected because settings changed during authentication");
                return Redirect($"{basePath}/auth/login?oidc_error=unauthorized");
            }

            if (current.Oidc is not { Enabled: true })
            {
                _logger.LogWarning("OIDC login callback rejected because OIDC is disabled");
                return Redirect($"{basePath}/auth/login?oidc_error=unauthorized");
            }

            if (!string.IsNullOrEmpty(current.Oidc.AuthorizedSubject) &&
                result.Subject != current.Oidc.AuthorizedSubject)
            {
                _logger.LogWarning("OIDC subject mismatch. Expected: {Expected}, Got: {Got}",
                    current.Oidc.AuthorizedSubject, result.Subject);
                return Redirect($"{basePath}/auth/login?oidc_error=unauthorized");
            }

            TokenResponse tokenResponse = await GenerateTokenResponse(current);

            // Store tokens with a one-time code (never put tokens in the URL)
            string oneTimeCode = _oidcAuthService.StoreOneTimeCode(
                tokenResponse.AccessToken,
                tokenResponse.RefreshToken,
                tokenResponse.ExpiresIn);

            _logger.LogInformation("User {Username} authenticated via OIDC (subject: {Subject})",
                current.Username, result.Subject);

            return Redirect($"{basePath}/auth/oidc/callback?code={Uri.EscapeDataString(oneTimeCode)}");
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    [HttpPost("oidc/exchange")]
    public IActionResult ExchangeOidcCode([FromBody] OidcExchangeRequest request)
    {
        var result = _oidcAuthService.ExchangeOneTimeCode(request.Code);

        if (result is null)
        {
            return this.ProblemResult(StatusCodes.Status404NotFound, "Invalid or expired code");
        }

        return Ok(new TokenResponse
        {
            AccessToken = result.AccessToken,
            RefreshToken = result.RefreshToken,
            ExpiresIn = result.ExpiresIn
        });
    }

    private string GetOidcCallbackUrl(string? redirectUrl = null)
    {
        var baseUrl = string.IsNullOrEmpty(redirectUrl)
            ? HttpContext.GetExternalBaseUrl()
            : redirectUrl.TrimEnd('/');
        return $"{baseUrl}/api/auth/oidc/callback";
    }

    private async Task<TokenResponse> GenerateTokenResponse(User user, Guid? sessionId = null)
    {
        var accessToken = _jwtService.GenerateAccessToken(user);
        var refreshToken = _jwtService.GenerateRefreshToken();

        _usersContext.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            SessionId = sessionId ?? Guid.NewGuid(),
            TokenHash = HashRefreshToken(refreshToken),
            ExpiresAt = _timeProvider.GetUtcNow().AddDays(7),
            CreatedAt = _timeProvider.GetUtcNow()
        });

        await _usersContext.SaveChangesAsync();

        return new TokenResponse
        {
            AccessToken = accessToken,
            RefreshToken = refreshToken,
            ExpiresIn = 3600 // seconds
        };
    }

    /// <summary>
    /// Claims an unused recovery code.
    /// Call this while holding <see cref="UsersContext.Lock"/>.
    /// </summary>
    private async Task<bool> TryUseRecoveryCode(User user, string code)
    {
        List<RecoveryCode> unusedCodes = await _usersContext.RecoveryCodes
            .Where(r => r.UserId == user.Id && !r.IsUsed)
            .ToListAsync();

        foreach (var recoveryCode in unusedCodes)
        {
            if (_totpService.VerifyRecoveryCode(code, recoveryCode.CodeHash))
            {
                recoveryCode.IsUsed = true;
                recoveryCode.UsedAt = _timeProvider.GetUtcNow();
                await _usersContext.SaveChangesAsync();

                _logger.LogWarning("Recovery code used for user {Username}", user.Username);
                return true;
            }
        }

        return false;
    }

    private static string GenerateApiKey()
    {
        var bytes = new byte[Constants.TokenByteLength];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string HashRefreshToken(string token)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(token);
        var hash = SHA256.HashData(bytes);
        return Convert.ToBase64String(hash);
    }

    /// <summary>
    /// Lets the owner continue an unfinished setup after the token expired or the page was reloaded.
    /// Call this while holding <see cref="UsersContext.Lock"/>.
    /// </summary>
    private async Task<IActionResult> RenewSetupToken(User user, CreateAccountRequest request)
    {
        if (user.SetupCompleted)
        {
            return this.ProblemResult(StatusCodes.Status409Conflict, "Account already exists");
        }

        if (_loginAttemptTracker.GetLockoutSecondsRemaining(user) is { } remaining)
        {
            throw new RateLimitException("Account is locked", remaining);
        }

        bool passwordValid = _passwordService.VerifyPassword(request.Password, user.PasswordHash);
        bool usernameValid = string.Equals(user.Username, request.Username, StringComparison.OrdinalIgnoreCase);

        if (!passwordValid || !usernameValid)
        {
            await _loginAttemptTracker.IncrementFailedAttempts(user.Id);
            return this.ProblemResult(
                StatusCodes.Status409Conflict,
                "Account already exists. Enter its username and password to continue the setup.");
        }

        await _loginAttemptTracker.ResetFailedAttempts(user.Id);

        return Ok(new SetupAccountResponse
        {
            UserId = user.Id,
            SetupToken = _jwtService.GenerateSetupToken(user.Id)
        });
    }

    private IActionResult? ValidateSetupToken(User user, string? token)
    {
        Guid? tokenUserId = string.IsNullOrEmpty(token) ? null : _jwtService.ValidateSetupToken(token);

        if (tokenUserId != user.Id)
        {
            return this.ProblemResult(StatusCodes.Status401Unauthorized, "Invalid or expired setup token");
        }

        return null;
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
}
