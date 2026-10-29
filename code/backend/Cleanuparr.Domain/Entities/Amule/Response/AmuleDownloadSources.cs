using System.Text.Json.Serialization;

namespace Cleanuparr.Domain.Entities.Amule.Response;

public sealed record AmuleDownloadSources
{
    [JsonPropertyName("total")]
    public int Total { get; init; }

    [JsonPropertyName("unavailable")]
    public int Unavailable { get; init; }

    [JsonPropertyName("transferring")]
    public int Transferring { get; init; }

    [JsonPropertyName("a4af")]
    public int A4af { get; init; }
}
