using System.Text.Json.Serialization;

namespace Cleanuparr.Domain.Entities.Amule.Response;

public sealed record AmuleDownloadProgress
{
    [JsonPropertyName("percent")]
    public double Percent { get; init; }
}
