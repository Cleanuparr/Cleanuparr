namespace Cleanuparr.Api.Features.Seeker.Models;

internal sealed class UpgradeSqlRow
{
    public Guid ArrInstanceId { get; set; }
    public long ExternalItemId { get; set; }
    public long EpisodeId { get; set; }
    public string ItemType { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public int PreviousScore { get; set; }
    public int NewScore { get; set; }
    public int CutoffScore { get; set; }
    public DateTimeOffset UpgradedAt { get; set; }
}
