using System.Text.Json.Serialization;

namespace Cleanuparr.Domain.Entities.Amule.Response;

/// <summary>
/// A shared file with the fields only the detail call returns.
/// </summary>
public sealed record AmuleSharedFileDetail : AmuleSharedFile
{
    [JsonPropertyName("ecid")]
    public int Ecid { get; init; }

    [JsonPropertyName("directory")]
    public string? Directory { get; init; }

    [JsonPropertyName("upload_ratio")]
    public double UploadRatio { get; init; }
}
