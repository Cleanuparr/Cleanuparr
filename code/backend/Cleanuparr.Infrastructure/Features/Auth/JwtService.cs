using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Cleanuparr.Persistence.Models.Auth;
using Cleanuparr.Shared.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

namespace Cleanuparr.Infrastructure.Features.Auth;

public sealed class JwtService : IJwtService
{
    public const string TokenTypeClaim = "token_type";
    public const string AccessTokenType = "access";
    public const string LoginTokenType = "login";
    public const string SetupTokenType = "setup";
    public const string PlexPinTokenType = "plex_pin";

    private const string Issuer = "Cleanuparr";
    private const string Audience = "Cleanuparr";
    private const string PlexPinClaim = "pin_id";

    // The bearer pipeline accepts only Audience, so a login token never authenticates a request
    private const string LoginAudience = "Cleanuparr-login";
    private const string SetupAudience = "Cleanuparr-setup";
    private const string PlexPinAudience = "Cleanuparr-plex-pin";
    private static readonly TimeSpan AccessTokenLifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan LoginTokenLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SetupTokenLifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan PlexPinTokenLifetime = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Tight tolerance: the issuing server also validates the token.
    /// </summary>
    public static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    private readonly byte[] _signingKey;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<JwtService>? _logger;

    public JwtService(TimeProvider timeProvider, ILogger<JwtService>? logger = null)
    {
        _logger = logger;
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

    public string GeneratePlexPinToken(int pinId)
    {
        Claim[] claims =
        [
            new Claim(PlexPinClaim, pinId.ToString(CultureInfo.InvariantCulture)),
            new Claim(TokenTypeClaim, PlexPinTokenType)
        ];

        return GenerateToken(claims, PlexPinAudience, PlexPinTokenLifetime);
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

    public int? ValidatePlexPinToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        ClaimsPrincipal? principal = ValidateToken(token, PlexPinAudience);
        if (principal is null || principal.FindFirst(TokenTypeClaim)?.Value != PlexPinTokenType)
        {
            return null;
        }

        string? pinClaim = principal.FindFirst(PlexPinClaim)?.Value;
        return int.TryParse(pinClaim, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pinId)
            ? pinId
            : null;
    }

    public byte[] GetOrCreateSigningKey()
    {
        string keyPath = GetSigningKeyPath();
        string tempPath = keyPath + ".tmp";

        if (File.Exists(tempPath))
        {
            File.Delete(tempPath);
        }

        if (File.Exists(keyPath))
        {
            byte[] existingKey = File.ReadAllBytes(keyPath);
            if (existingKey.Length >= Constants.TokenByteLength)
            {
                return existingKey;
            }

            LogKeyReplaced(keyPath, existingKey.Length);
        }

        byte[] key = new byte[Constants.TokenByteLength];
        using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
        {
            rng.GetBytes(key);
        }

        WriteSigningKey(keyPath, tempPath, key);
        return key;
    }

    /// <summary>
    /// Deletes the signing key, so that the next read creates a new one and every older token is rejected.
    /// </summary>
    public static void DeleteSigningKey()
    {
        string keyPath = GetSigningKeyPath();

        if (File.Exists(keyPath))
        {
            File.Delete(keyPath);
        }
    }

    private static string GetSigningKeyPath() =>
        Path.GetFullPath(Path.Combine(ConfigurationPathProvider.GetConfigPath(), "jwt-key.bin"));

    private void LogKeyReplaced(string keyPath, int actualLength)
    {
        const string message = "Signing key {KeyPath} is only {ActualBytes} of {ExpectedBytes} bytes; generated a new key. Open logins must be renewed.";

        if (_logger is not null)
        {
            _logger.LogWarning(message, keyPath, actualLength, Constants.TokenByteLength);
            return;
        }

        Serilog.Log.Warning(message, keyPath, actualLength, Constants.TokenByteLength);
    }

    private static void WriteSigningKey(string keyPath, string tempPath, byte[] key)
    {
        string? directory = Path.GetDirectoryName(keyPath);
        if (directory is not null && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }

        try
        {
            using (FileStream stream = new(tempPath, ConfigFilePermissions.CreateNewFileOptions()))
            {
                stream.Write(key);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, keyPath, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }

            throw;
        }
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
