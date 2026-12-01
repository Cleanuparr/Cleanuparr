using System.Text.Json.Serialization;

namespace Cleanuparr.Domain.Entities.Amule.Request;

public sealed record AmuleLoginRequest
{
    [JsonPropertyName("password")]
    public string Password { get; init; } = string.Empty;
}
