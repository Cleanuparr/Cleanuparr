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
    byte[] GetOrCreateSigningKey();
}
