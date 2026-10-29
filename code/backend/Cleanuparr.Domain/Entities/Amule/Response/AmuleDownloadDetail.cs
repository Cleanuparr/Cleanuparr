using System.Text.Json.Serialization;

namespace Cleanuparr.Domain.Entities.Amule.Response;

/// <summary>
/// A single download with the fields only the detail call returns.
/// </summary>
public sealed record AmuleDownloadDetail
{
    [JsonPropertyName("hash")]
    public string? Hash { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("ed2k_link")]
    public string? Ed2kLink { get; init; }

    [JsonPropertyName("size_bytes")]
    public long SizeBytes { get; init; }

    [JsonPropertyName("completed_bytes")]
    public long CompletedBytes { get; init; }

    [JsonPropertyName("transferred_bytes")]
    public long TransferredBytes { get; init; }

    [JsonPropertyName("speed_bytes_per_second")]
    public long SpeedBytesPerSecond { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("priority")]
    public string? Priority { get; init; }

    [JsonPropertyName("category_index")]
    public int CategoryIndex { get; init; }

    [JsonPropertyName("sources")]
    public AmuleDownloadSources? Sources { get; init; }

    [JsonPropertyName("progress")]
    public AmuleDownloadProgress? Progress { get; init; }

    [JsonPropertyName("ecid")]
    public int Ecid { get; init; }

    [JsonPropertyName("directory")]
    public string? Directory { get; init; }

    [JsonPropertyName("part_file_name")]
    public string? PartFileName { get; init; }

    [JsonPropertyName("last_seen_complete_at")]
    public long? LastSeenCompleteAt { get; init; }

    [JsonPropertyName("last_received_at")]
    public long? LastReceivedAt { get; init; }

    [JsonPropertyName("active_seconds")]
    public long ActiveSeconds { get; init; }

    [JsonPropertyName("remaining_seconds")]
    public long? RemainingSeconds { get; init; }
}
