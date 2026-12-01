using System.Text.Json.Serialization;

namespace Cleanuparr.Domain.Entities.Amule.Response;

public sealed record AmuleSharedResponse
{
    [JsonPropertyName("shared")]
    public List<AmuleSharedFile>? Shared { get; init; }

    [JsonPropertyName("total")]
    public int Total { get; init; }
}
