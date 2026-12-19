using System.Text.Json.Serialization;

namespace Cleanuparr.Domain.Entities.Amule.Response;

public sealed record AmuleVersionResponse
{
    [JsonPropertyName("amuleapi_version")]
    public string? AmuleapiVersion { get; init; }
}
