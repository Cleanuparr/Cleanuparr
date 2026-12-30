using System.ComponentModel.DataAnnotations;

namespace Cleanuparr.Api.Features.Auth.Contracts.Requests;

public sealed record PlexLoginVerifyRequest
{
    [Required]
    public required int PinId { get; init; }

    public string? PinToken { get; init; }
}
