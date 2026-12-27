namespace Cleanuparr.Api.Features.Seeker.Models;

internal sealed class ScoreEntryCount
{
    public Guid ArrInstanceId { get; set; }
    public int TotalTracked { get; set; }
    public int BelowCutoff { get; set; }
    public int Monitored { get; set; }
}
