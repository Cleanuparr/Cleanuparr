using Cleanuparr.Domain.Enums;
using Cleanuparr.Persistence.Models.State;

namespace Cleanuparr.Infrastructure.Extensions;

public static class JobRunQueryExtensions
{
    /// <summary>
    /// The finished runs of one job type, newest first.
    /// </summary>
    /// <remarks>
    /// Read one type at a time: a GroupBy over all types makes the database sort the whole run history (#946).
    /// </remarks>
    public static IQueryable<JobRun> FinishedRunsNewestFirst(this IQueryable<JobRun> runs, JobType type)
    {
        // Unfinished runs have no status yet, so they never mask the previous outcome.
        return runs
            .Where(j => j.Type == type && j.Status != null)
            .OrderByDescending(j => j.StartedAt);
    }
}
