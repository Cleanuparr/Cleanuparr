using System.Text.Json.Serialization;

namespace Cleanuparr.Domain.Entities.Amule.Request;

public sealed record AmuleDownloadActionRequest
{
    [JsonPropertyName("action")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Action { get; init; }
}
