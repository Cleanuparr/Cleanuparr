namespace Cleanuparr.Api.Features.Events.Models;

internal sealed class BucketTypeCount
{
    public string Bucket { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public int Count { get; set; }
}
