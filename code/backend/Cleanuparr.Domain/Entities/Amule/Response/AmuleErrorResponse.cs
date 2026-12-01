using System.Text.Json.Serialization;

namespace Cleanuparr.Domain.Entities.Amule.Response;

public sealed record AmuleErrorResponse
{
    [JsonPropertyName("error")]
    public AmuleError? Error { get; init; }
}
