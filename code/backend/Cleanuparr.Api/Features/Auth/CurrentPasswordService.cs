using System.Security.Claims;
using Cleanuparr.Api.Extensions;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.Auth;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Cleanuparr.Api.Features.Auth;

/// <summary>
/// Checks the <c>X-Current-Password</c> header for actions that need the account password.
/// </summary>
public sealed class CurrentPasswordService
{
    public const string HeaderName = "X-Current-Password";
    public const string PasswordRequiredCode = "password_required";

    private readonly UsersContext _usersContext;
    private readonly IPasswordService _passwordService;
    private readonly LoginAttemptTracker _loginAttemptTracker;
    private readonly ProblemDetailsFactory _problemDetailsFactory;

    public CurrentPasswordService(
        UsersContext usersContext,
        IPasswordService passwordService,
        LoginAttemptTracker loginAttemptTracker,
        ProblemDetailsFactory problemDetailsFactory)
    {
        _usersContext = usersContext;
        _passwordService = passwordService;
        _loginAttemptTracker = loginAttemptTracker;
        _problemDetailsFactory = problemDetailsFactory;
    }

    /// <summary>
    /// Returns <c>null</c> when the request may continue, or the error response when it must stop.
    /// Throws <see cref="RateLimitException"/> while the account is locked.
    /// </summary>
    public async Task<IActionResult?> ValidateAsync(HttpContext httpContext)
    {
        string encodedPassword = httpContext.Request.Headers[HeaderName].ToString();
        if (string.IsNullOrEmpty(encodedPassword))
        {
            return CreatePasswordRequired(httpContext, "Password required");
        }

        string password = Uri.UnescapeDataString(encodedPassword);

        Guid? userId = TryGetUserId(httpContext.User);
        if (userId is null)
        {
            return _problemDetailsFactory.ProblemResult(
                httpContext, StatusCodes.Status401Unauthorized, "Unauthorized");
        }

        await UsersContext.Lock.WaitAsync(httpContext.RequestAborted);

        try
        {
            User? user = await _usersContext.Users.FirstOrDefaultAsync(u => u.Id == userId.Value);
            if (user is null)
            {
                return _problemDetailsFactory.ProblemResult(
                    httpContext, StatusCodes.Status401Unauthorized, "Unauthorized");
            }

            if (_loginAttemptTracker.GetLockoutSecondsRemaining(user) is { } remaining)
            {
                throw new RateLimitException("Account is locked", remaining);
            }

            if (!_passwordService.VerifyPassword(password, user.PasswordHash))
            {
                int retryAfterSeconds = await _loginAttemptTracker.IncrementFailedAttempts(user.Id);
                return CreatePasswordRequired(
                    httpContext,
                    "Invalid password",
                    new Dictionary<string, object?> { ["retryAfterSeconds"] = retryAfterSeconds });
            }

            // Password-only confirmation leaves a 2FA-enabled login incomplete.
            if (!user.TotpEnabled)
            {
                await _loginAttemptTracker.ResetFailedAttempts(user.Id);
            }

            return null;
        }
        finally
        {
            UsersContext.Lock.Release();
        }
    }

    private static Guid? TryGetUserId(ClaimsPrincipal user)
    {
        string? claim = user.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(claim, out Guid userId) ? userId : null;
    }

    private ObjectResult CreatePasswordRequired(
        HttpContext httpContext,
        string detail,
        Dictionary<string, object?>? extraExtensions = null)
    {
        Dictionary<string, object?> extensions = new()
        {
            ["code"] = PasswordRequiredCode,
        };

        if (extraExtensions is not null)
        {
            foreach (KeyValuePair<string, object?> extension in extraExtensions)
            {
                extensions[extension.Key] = extension.Value;
            }
        }

        return _problemDetailsFactory.ProblemResult(
            httpContext, StatusCodes.Status403Forbidden, detail, extensions: extensions);
    }
}
