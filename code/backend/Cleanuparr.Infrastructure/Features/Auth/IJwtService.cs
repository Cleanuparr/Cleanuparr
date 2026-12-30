using Cleanuparr.Persistence.Models.Auth;

namespace Cleanuparr.Infrastructure.Features.Auth;

public interface IJwtService
{
    string GenerateAccessToken(User user);
    string GenerateLoginToken(Guid userId);

    /// <summary>
    /// Creates a token that only the 2FA and Plex steps of the first-run setup accept.
    /// </summary>
    string GenerateSetupToken(Guid userId);
    string GenerateRefreshToken();
    Guid? ValidateLoginToken(string token);

    /// <summary>
    /// Returns the user ID of a valid setup token, or null.
    /// </summary>
    Guid? ValidateSetupToken(string token);

    /// <summary>
    /// Creates a token bound to a Plex PIN so only the browser that requested it can finish the login.
    /// </summary>
    string GeneratePlexPinToken(int pinId);

    /// <summary>
    /// Returns the PIN ID of a valid Plex PIN token, or null.
    /// </summary>
    int? ValidatePlexPinToken(string? token);
    byte[] GetOrCreateSigningKey();
}
