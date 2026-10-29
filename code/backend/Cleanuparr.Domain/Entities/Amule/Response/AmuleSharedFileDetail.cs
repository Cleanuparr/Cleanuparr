using System.Text.Json.Serialization;

namespace Cleanuparr.Domain.Entities.Amule.Response;

/// <summary>
/// A shared file with the fields only the detail call returns.
/// </summary>
public sealed record AmuleSharedFileDetail
{
    [JsonPropertyName("hash")]
    public string? Hash { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("ed2k_link")]
    public string? Ed2kLink { get; init; }

    [JsonPropertyName("size_bytes")]
    public long SizeBytes { get; init; }

    [JsonPropertyName("incomplete")]
    public bool Incomplete { get; init; }

    [JsonPropertyName("uploaded_bytes_session")]
    public long UploadedBytesSession { get; init; }

    [JsonPropertyName("uploaded_bytes_total")]
    public long UploadedBytesTotal { get; init; }

    [JsonPropertyName("upload_speed_bytes_per_second")]
    public long UploadSpeedBytesPerSecond { get; init; }

    [JsonPropertyName("uploading_client_count")]
    public int UploadingClientCount { get; init; }

    [JsonPropertyName("last_upload_at")]
    public long? LastUploadAt { get; init; }

    [JsonPropertyName("shared_since_at")]
    public long? SharedSinceAt { get; init; }

    [JsonPropertyName("ecid")]
    public int Ecid { get; init; }

    [JsonPropertyName("directory")]
    public string? Directory { get; init; }

    [JsonPropertyName("upload_ratio")]
    public double UploadRatio { get; init; }
}
