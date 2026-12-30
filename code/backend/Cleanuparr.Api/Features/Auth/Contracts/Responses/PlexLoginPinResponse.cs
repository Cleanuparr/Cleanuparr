namespace Cleanuparr.Api.Features.Auth.Contracts.Responses;

public sealed record PlexLoginPinResponse
{
    public required int PinId { get; init; }
    public required string AuthUrl { get; init; }
    public required string PinToken { get; init; }
}
