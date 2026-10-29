using System.Text.Json.Serialization;

namespace Cleanuparr.Domain.Entities.Amule.Response;

public sealed record AmuleError
{
    [JsonPropertyName("code")]
    public string? Code { get; init; }

    [JsonPropertyName("message")]
    public string? Message { get; init; }
}
