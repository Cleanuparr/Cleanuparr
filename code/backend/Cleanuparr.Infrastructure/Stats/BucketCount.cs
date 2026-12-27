namespace Cleanuparr.Infrastructure.Stats;

/// <summary>
/// One row of the timeline query
/// </summary>
internal sealed class BucketCount
{
    public string Bucket { get; set; } = string.Empty;

    public int Count { get; set; }
}
