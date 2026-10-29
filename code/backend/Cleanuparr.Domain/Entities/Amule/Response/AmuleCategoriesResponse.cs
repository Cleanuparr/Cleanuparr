using System.Text.Json.Serialization;

namespace Cleanuparr.Domain.Entities.Amule.Response;

public sealed record AmuleCategoriesResponse
{
    [JsonPropertyName("categories")]
    public List<AmuleCategory>? Categories { get; init; }

    [JsonPropertyName("total")]
    public int Total { get; init; }
}
