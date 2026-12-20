using Cleanuparr.Domain.Enums;

namespace Cleanuparr.Infrastructure.Models;

public class JobInfo
{
    public string Name { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Schedule { get; set; } = string.Empty;
    public DateTimeOffset? NextRunTime { get; set; }
    public DateTimeOffset? PreviousRunTime { get; set; }
    public string JobType { get; set; } = string.Empty;

    /// <summary>
    /// Outcome of the latest finished run, or null when the job never finished a run.
    /// </summary>
    public JobRunStatus? LastRunStatus { get; set; }

    /// <summary>
    /// Error message of the latest finished run when it failed.
    /// </summary>
    public string? LastRunError { get; set; }
}
