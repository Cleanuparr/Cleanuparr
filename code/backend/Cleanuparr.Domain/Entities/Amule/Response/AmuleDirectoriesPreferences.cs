using System.Text.Json.Serialization;

namespace Cleanuparr.Domain.Entities.Amule.Response;

public sealed record AmuleDirectoriesPreferences
{
    [JsonPropertyName("incoming_path")]
    public string? IncomingPath { get; init; }

    [JsonPropertyName("temp_path")]
    public string? TempPath { get; init; }
}
