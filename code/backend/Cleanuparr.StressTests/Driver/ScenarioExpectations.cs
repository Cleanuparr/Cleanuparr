using Cleanuparr.StressTests.Mock;

namespace Cleanuparr.StressTests.Driver;

public static class ScenarioExpectations
{
    public static IReadOnlyList<string> LongRunJobFailures(
        IReadOnlyList<string> jobTypes,
        IReadOnlyDictionary<string, IReadOnlyList<JobRunSnapshot>> runsByType)
    {
        List<string> failed = [];
        foreach (string jobType in jobTypes)
        {
            IReadOnlyList<JobRunSnapshot> runs = runsByType.GetValueOrDefault(jobType) ?? [];
            bool hasCompleted = runs.Any(run =>
                run.CompletedAt is not null
                && string.Equals(run.Status, "completed", StringComparison.OrdinalIgnoreCase));
            bool hasFailed = runs.Any(run =>
                string.Equals(run.Status, "failed", StringComparison.OrdinalIgnoreCase));
            if (!hasCompleted || hasFailed)
            {
                failed.Add(jobType);
            }
        }

        return failed;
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
        if (relevant.Count != expectedHashes.Count * repeats)
        {
            return false;
        }

        HashSet<string> actualHashes = relevant
            .Select(change => change.Hash)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return actualHashes.SetEquals(expectedHashes);
    }
}
