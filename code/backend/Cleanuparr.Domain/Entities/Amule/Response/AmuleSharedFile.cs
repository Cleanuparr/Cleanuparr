using System.Text.Json.Serialization;

namespace Cleanuparr.Domain.Entities.Amule.Response;

/// <summary>
/// A file aMule shares, finished or not.
/// </summary>
public record AmuleSharedFile
{
    [JsonPropertyName("hash")]
    public string? Hash { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("size_bytes")]
    public long SizeBytes { get; init; }

    [JsonPropertyName("incomplete")]
    public bool Incomplete { get; init; }

    [JsonPropertyName("uploaded_bytes_total")]
    public long UploadedBytesTotal { get; init; }

    [JsonPropertyName("last_upload_at")]
    public long? LastUploadAt { get; init; }

    [JsonPropertyName("shared_since_at")]
    public long? SharedSinceAt { get; init; }
}
