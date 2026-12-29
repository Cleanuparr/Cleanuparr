using Cleanuparr.StressTests.Mock;

namespace Cleanuparr.StressTests.Driver;

public static class ScenarioExpectations
{
    // A job that starts later than this before the end may still be running.
    private static readonly TimeSpan JobFinishAllowance = TimeSpan.FromMinutes(1);

    public static IReadOnlyList<string> LongRunJobFailures(
        IReadOnlyDictionary<string, TimeSpan> jobIntervals,
        IReadOnlyDictionary<string, IReadOnlyList<JobRunSnapshot>> runsByType,
        DateTimeOffset startedAt,
        DateTimeOffset endedAt)
    {
        List<string> failed = [];
        foreach ((string jobType, TimeSpan interval) in jobIntervals)
        {
            IReadOnlyList<JobRunSnapshot> runs = runsByType.GetValueOrDefault(jobType) ?? [];
            bool hasCompleted = runs.Any(run =>
                run.CompletedAt is not null
                && string.Equals(run.Status, "completed", StringComparison.OrdinalIgnoreCase));
            bool hasFailed = runs.Any(run =>
                string.Equals(run.Status, "failed", StringComparison.OrdinalIgnoreCase));
            bool wasDue = NextRunAfter(startedAt, interval) + JobFinishAllowance <= endedAt;
            if (hasFailed || (wasDue && !hasCompleted))
            {
                failed.Add(jobType);
            }
        }

        return failed;
    }

    private static DateTimeOffset NextRunAfter(DateTimeOffset startedAt, TimeSpan interval)
    {
        long runsBefore = startedAt.UtcTicks / interval.Ticks;
        return new DateTimeOffset((runsBefore + 1) * interval.Ticks, TimeSpan.Zero);
    }

    public static bool StrikesMatch(long actual, long expected)
    {
        return expected > 0 && actual == expected;
    }

    public static bool OrphansMoved(long before, long after, long expected)
    {
        return expected > 0 && before - after == expected;
    }

    public static bool CategoryChangesMatch(
        IReadOnlyCollection<string> expectedHashes,
        IReadOnlyCollection<CategoryChange> changes,
        string targetCategory,
        int repeats)
    {
        if (expectedHashes.Count == 0 || repeats < 1)
        {
            return false;
        }

        List<CategoryChange> relevant = changes
            .Where(change => !change.IsTag
                && string.Equals(change.Category, targetCategory, StringComparison.OrdinalIgnoreCase))
            .ToList();
        HashSet<string> expected = new(expectedHashes, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, int> counts = new(StringComparer.OrdinalIgnoreCase);
        foreach (CategoryChange change in relevant)
        {
            counts[change.Hash] = counts.GetValueOrDefault(change.Hash) + 1;
            if (!expected.Contains(change.Hash))
            {
                return false;
            }
        }

        return counts.Count == expected.Count
            && expected.All(hash => counts.GetValueOrDefault(hash) == repeats);
    }
}
