using System.ComponentModel.DataAnnotations;

namespace Cleanuparr.Api.Features.Auth.Contracts.Requests;

/// <summary>
/// Finishes a Plex login that <c>login/plex/pin</c> started
/// </summary>
public sealed record PlexLoginVerifyRequest
{
    /// <summary>
    /// The PIN id from the answer of <c>login/plex/pin</c>
    /// </summary>
    [Required]
    public required int PinId { get; init; }

    /// <summary>
    /// The token returned with the PIN, without it the login is refused with 401
    /// </summary>
    public string? PinToken { get; init; }
}
