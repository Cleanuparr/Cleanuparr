using System.Text.Json.Serialization;

namespace Cleanuparr.Domain.Entities.Amule.Request;

public sealed record AmuleCreateCategoryRequest
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("save_path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SavePath { get; init; }
}
