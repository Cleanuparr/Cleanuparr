using System.Text.Json.Serialization;

namespace Cleanuparr.Infrastructure.Features.Auth;

internal sealed class PlexAccountResponse
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("username")]
    public string Username { get; set; } = string.Empty;

    [JsonPropertyName("email")]
    public string? Email { get; set; }
}
