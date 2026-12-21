namespace Cleanuparr.Api.Features.Auth.Contracts.Responses;

public sealed record AccountInfoResponse
{
    public required string Username { get; init; }
    public required bool PlexLinked { get; init; }
    public string? PlexUsername { get; init; }
    public required bool TwoFactorEnabled { get; init; }
    public required string ApiKeyPreview { get; init; }

    /// <summary>
    /// True when <c>CLEANUPARR_API_KEY</c> sets the key, which blocks regeneration.
    /// </summary>
    public required bool ApiKeyFromEnvironment { get; init; }
}
