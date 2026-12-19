using System.Text.Json.Serialization;

namespace Cleanuparr.Domain.Entities.Amule.Request;

/// <summary>
/// The file a delete must still match, copied from the shared detail call.
/// </summary>
public sealed record AmuleSharedConfirmedTarget
{
    [JsonPropertyName("ecid")]
    public int Ecid { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("directory")]
    public string Directory { get; init; } = string.Empty;

    [JsonPropertyName("incomplete")]
    public bool Incomplete { get; init; }
}
