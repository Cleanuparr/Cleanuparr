using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Cleanuparr.Persistence.Models.Auth;
using Cleanuparr.Shared.Helpers;
using Microsoft.IdentityModel.Tokens;

namespace Cleanuparr.Infrastructure.Features.Auth;

public sealed class JwtService : IJwtService
{
    public const string TokenTypeClaim = "token_type";
    public const string AccessTokenType = "access";
    public const string LoginTokenType = "login";
    public const string SetupTokenType = "setup";

    private const string Issuer = "Cleanuparr";
    private const string Audience = "Cleanuparr";

    // The bearer pipeline accepts only Audience, so a login token never authenticates a request
    private const string LoginAudience = "Cleanuparr-login";
    private const string SetupAudience = "Cleanuparr-setup";
    private static readonly TimeSpan AccessTokenLifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan LoginTokenLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SetupTokenLifetime = TimeSpan.FromHours(1);

    /// <summary>
    /// Tight tolerance: the issuing server also validates the token.
    /// </summary>
    public static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    private readonly byte[] _signingKey;
    private readonly TimeProvider _timeProvider;

    public JwtService(TimeProvider timeProvider)
    {
        _signingKey = GetOrCreateSigningKey();
        _timeProvider = timeProvider;
    }

    public string GenerateAccessToken(User user)
    {
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(TokenTypeClaim, AccessTokenType)
        };

        return GenerateToken(claims, Audience, AccessTokenLifetime);
    }

    public string GenerateLoginToken(Guid userId)
    {
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(TokenTypeClaim, LoginTokenType)
        };

        return GenerateToken(claims, LoginAudience, LoginTokenLifetime);
    }

    public string GenerateSetupToken(Guid userId)
    {
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(TokenTypeClaim, SetupTokenType)
        };

        return GenerateToken(claims, SetupAudience, SetupTokenLifetime);
    }

    public string GenerateRefreshToken()
    {
        var bytes = new byte[Constants.TokenByteLength];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(bytes);
        return Convert.ToBase64String(bytes);
    }

    public Guid? ValidateLoginToken(string token)
    {
        return ValidateTokenForUser(token, LoginAudience, LoginTokenType);
    }

    public Guid? ValidateSetupToken(string token)
    {
        return ValidateTokenForUser(token, SetupAudience, SetupTokenType);
    }

    public byte[] GetOrCreateSigningKey()
    {
        var keyPath = Path.Combine(ConfigurationPathProvider.GetConfigPath(), "jwt-key.bin");

        if (File.Exists(keyPath))
        {
            return File.ReadAllBytes(keyPath);
        }

        var key = new byte[Constants.TokenByteLength];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(key);

        var directory = Path.GetDirectoryName(keyPath);
        if (directory is not null && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using FileStream stream = new(keyPath, ConfigFilePermissions.CreateNewFileOptions());
        stream.Write(key);
        return key;
    }

    private Guid? ValidateTokenForUser(string token, string audience, string tokenType)
    {
        var principal = ValidateToken(token, audience);
        if (principal is null)
        {
            return null;
        }

        if (principal.FindFirst(TokenTypeClaim)?.Value != tokenType)
        {
            return null;
        }

        var userIdClaim = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(userIdClaim, out var userId) ? userId : null;
    }

    private string GenerateToken(Claim[] claims, string audience, TimeSpan lifetime)
    {
        var key = new SymmetricSecurityKey(_signingKey);
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: Issuer,
            audience: audience,
            claims: claims,
            expires: _timeProvider.GetUtcNow().Add(lifetime).UtcDateTime,
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private ClaimsPrincipal? ValidateToken(string token, string audience)
    {
        var key = new SymmetricSecurityKey(_signingKey);
        var handler = new JwtSecurityTokenHandler();

        try
        {
            return handler.ValidateToken(token, new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = Issuer,
                ValidateAudience = true,
                ValidAudience = audience,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = key,
                ClockSkew = ClockSkew
            }, out _);
        }
        catch
        {
            return null;
        }
    }
}
