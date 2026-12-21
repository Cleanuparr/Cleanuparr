using Cleanuparr.Domain.Enums;

namespace Cleanuparr.Infrastructure.Stats;

/// <summary>
/// Run stats for a single job type within the timeframe, enriched with the next scheduled run.
/// </summary>
public class JobTypeV2Stats
{
    /// <summary>
    /// Total runs of this job type in the timeframe.
    /// </summary>
    public int Total { get; set; }

    /// <summary>
    /// Runs of this job type that completed successfully.
    /// </summary>
    public int Completed { get; set; }

    /// <summary>
    /// Runs of this job type that failed.
    /// </summary>
    public int Failed { get; set; }

    /// <summary>
    /// When this job type last ran, or null if it never ran in the timeframe.
    /// </summary>
    public DateTimeOffset? LastRunAt { get; set; }

    /// <summary>
    /// Outcome of the latest finished run in the timeframe, or null if none finished.
    /// </summary>
    public JobRunStatus? LastRunStatus { get; set; }

    /// <summary>
    /// Error message of the latest finished run when it failed.
    /// </summary>
    public string? LastRunError { get; set; }

    /// <summary>
    /// When this job type is next scheduled to run, or null if it is not scheduled.
    /// </summary>
    public DateTimeOffset? NextRunAt { get; set; }
}
