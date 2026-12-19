using System.Text.Json.Serialization;

namespace Cleanuparr.Domain.Entities.Amule.Request;

public sealed record AmuleSharedDeleteRequest
{
    [JsonPropertyName("confirmed_target")]
    public AmuleSharedConfirmedTarget ConfirmedTarget { get; init; } = new();
}
