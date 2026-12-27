namespace Cleanuparr.Api.Features.Auth.Contracts.Responses;

/// <summary>
/// The admin account of an unfinished setup.
/// </summary>
public sealed record SetupAccountResponse
{
    public required Guid UserId { get; init; }

    /// <summary>
    /// Goes into the X-Setup-Token header of the 2FA and Plex setup steps. Valid for one hour.
    /// </summary>
    public required string SetupToken { get; init; }
}
