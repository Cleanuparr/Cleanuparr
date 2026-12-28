using Cleanuparr.Persistence.Models.Auth;

namespace Cleanuparr.Api.Features.Auth;

/// <summary>
/// Checks that the OIDC settings used to authenticate a callback still match the saved settings.
/// </summary>
public static class OidcSettingsMatcher
{
    public static bool Matches(string? issuerUrl, string? clientId, OidcConfig current)
    {
        return string.Equals(issuerUrl, current.IssuerUrl, StringComparison.Ordinal) &&
               string.Equals(clientId, current.ClientId, StringComparison.Ordinal);
    }
}
