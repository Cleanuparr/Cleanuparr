using System.Text.Json.Serialization;

namespace Cleanuparr.Domain.Entities.Amule.Response;

/// <summary>
/// A download in amuled's queue.
/// </summary>
public sealed record AmuleDownload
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
}
