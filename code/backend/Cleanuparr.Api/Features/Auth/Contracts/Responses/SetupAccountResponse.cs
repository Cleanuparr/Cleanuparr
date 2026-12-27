namespace Cleanuparr.Api.Features.Auth.Contracts.Responses;

public sealed record SetupAccountResponse
{
    public required Guid UserId { get; init; }
    public required string SetupToken { get; init; }
}
