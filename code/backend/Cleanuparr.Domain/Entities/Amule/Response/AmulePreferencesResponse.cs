using System.Text.Json.Serialization;

namespace Cleanuparr.Domain.Entities.Amule.Response;

public sealed record AmulePreferencesResponse
{
    [JsonPropertyName("directories")]
    public AmuleDirectoriesPreferences? Directories { get; init; }
}
