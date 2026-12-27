using System.Text.Json.Serialization;

namespace Cleanuparr.Infrastructure.Features.Auth;

internal sealed class PlexPinResponse
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("code")]
    public string Code { get; set; } = string.Empty;

    [JsonPropertyName("authToken")]
    public string? AuthToken { get; set; }
}
