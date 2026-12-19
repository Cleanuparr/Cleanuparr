using System.Text.Json.Serialization;

namespace Cleanuparr.Domain.Entities.Amule.Response;

public sealed record AmuleDownloadsResponse
{
    [JsonPropertyName("downloads")]
    public List<AmuleDownload>? Downloads { get; init; }

    [JsonPropertyName("total")]
    public int Total { get; init; }
}
