using System.Text.Json.Serialization;

namespace Cleanuparr.Domain.Entities.Amule.Response;

public sealed record AmuleHealthResponse
{
    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("ec_connected")]
    public bool EcConnected { get; init; }

    [JsonPropertyName("snapshot_ready")]
    public bool SnapshotReady { get; init; }
}
