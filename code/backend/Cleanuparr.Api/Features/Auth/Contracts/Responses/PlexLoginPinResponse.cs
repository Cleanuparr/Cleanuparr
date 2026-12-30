namespace Cleanuparr.Api.Features.Auth.Contracts.Responses;

/// <summary>
/// The PIN for a new Plex login
/// </summary>
public sealed record PlexLoginPinResponse
{
    /// <summary>
    /// The PIN id that Plex assigned
    /// </summary>
    public required int PinId { get; init; }

    /// <summary>
    /// The Plex page where the user approves the login
    /// </summary>
    public required string AuthUrl { get; init; }

    /// <summary>
    /// Proves that the caller started this login, valid for 15 minutes and sent back to <c>login/plex/verify</c>
    /// </summary>
    public required string PinToken { get; init; }
}
