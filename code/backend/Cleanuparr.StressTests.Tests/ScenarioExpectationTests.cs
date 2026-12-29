using Cleanuparr.StressTests.Driver;
using Cleanuparr.StressTests.Mock;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class ScenarioExpectationTests
{
    [Fact]
    public void A_job_that_moves_nothing_fails_the_orphan_expectation()
    {
        ScenarioExpectations.OrphansMoved(100, 100, 5).ShouldBeFalse();
        ScenarioExpectations.OrphansMoved(100, 95, 5).ShouldBeTrue();
        ScenarioExpectations.OrphansMoved(100, 95, 0).ShouldBeFalse();
    }

    [Fact]
    public void A_job_that_changes_nothing_fails_the_category_expectation()
    {
        HashSet<string> expected = new(StringComparer.OrdinalIgnoreCase) { "hash-a", "hash-b" };

        ScenarioExpectations.CategoryChangesMatch(expected, [], "cleanuparr-unlinked", 1).ShouldBeFalse();
        ScenarioExpectations.CategoryChangesMatch(
            expected,
            [new CategoryChange("hash-a", "cleanuparr-unlinked", false), new CategoryChange("hash-b", "cleanuparr-unlinked", false)],
            "cleanuparr-unlinked",
            1).ShouldBeTrue();
        ScenarioExpectations.CategoryChangesMatch(
            expected,
            [new CategoryChange("hash-a", "cleanuparr-unlinked", false), new CategoryChange("hash-x", "cleanuparr-unlinked", false)],
            "cleanuparr-unlinked",
            1).ShouldBeFalse();
        ScenarioExpectations.CategoryChangesMatch(
            expected,
            [new CategoryChange("hash-a", "cleanuparr-unlinked", false), new CategoryChange("hash-b", "other", false)],
            "cleanuparr-unlinked",
            1).ShouldBeFalse();
        ScenarioExpectations.CategoryChangesMatch(
            expected,
            [
                new CategoryChange("hash-a", "cleanuparr-unlinked", false),
                new CategoryChange("hash-b", "cleanuparr-unlinked", false),
                new CategoryChange("hash-a", "cleanuparr-unlinked", false),
                new CategoryChange("hash-b", "cleanuparr-unlinked", false),
            ],
            "cleanuparr-unlinked",
            2).ShouldBeTrue();
    }


    [Fact]
    public void Every_expected_hash_must_appear_exactly_repeats_times()
    {
        HashSet<string> expected = new(StringComparer.OrdinalIgnoreCase) { "hash-a", "hash-b" };

        ScenarioExpectations.CategoryChangesMatch(
            expected,
            [
                new CategoryChange("hash-a", "cleanuparr-unlinked", false),
                new CategoryChange("hash-a", "cleanuparr-unlinked", false),
                new CategoryChange("hash-a", "cleanuparr-unlinked", false),
                new CategoryChange("hash-b", "cleanuparr-unlinked", false),
            ],
            "cleanuparr-unlinked",
            2).ShouldBeFalse();

        ScenarioExpectations.CategoryChangesMatch(
            expected,
            [
                new CategoryChange("hash-a", "cleanuparr-unlinked", false),
                new CategoryChange("hash-a", "cleanuparr-unlinked", false),
                new CategoryChange("hash-b", "cleanuparr-unlinked", false),
                new CategoryChange("hash-b", "cleanuparr-unlinked", false),
            ],
            "cleanuparr-unlinked",
            2).ShouldBeTrue();
    }

    [Fact]
    public void Long_run_jobs_pass_only_with_a_completed_run_and_no_failed_run()
    {
        DateTimeOffset start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Dictionary<string, IReadOnlyList<JobRunSnapshot>> runs = new(StringComparer.Ordinal)
        {
            ["QueueCleaner"] =
            [
                new JobRunSnapshot(Guid.NewGuid(), start.AddMinutes(1), start.AddMinutes(2), "completed", null),
                new JobRunSnapshot(Guid.NewGuid(), start.AddMinutes(5), null, null, null),
            ],
            ["MalwareBlocker"] =
            [
                new JobRunSnapshot(Guid.NewGuid(), start.AddMinutes(1), start.AddMinutes(2), "completed", null),
                new JobRunSnapshot(Guid.NewGuid(), start.AddMinutes(3), start.AddMinutes(4), "failed", "boom"),
            ],
        };

        IReadOnlyList<string> failed = ScenarioExpectations.LongRunJobFailures(Every5Minutes("QueueCleaner", "MalwareBlocker"), runs, start, start.AddHours(1));

        failed.ShouldBe(["MalwareBlocker"]);
    }

    [Fact]
    public void Long_run_job_with_only_an_in_progress_run_fails()
    {
        DateTimeOffset start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Dictionary<string, IReadOnlyList<JobRunSnapshot>> runs = new(StringComparer.Ordinal)
        {
            ["Seeker"] = [new JobRunSnapshot(Guid.NewGuid(), start.AddMinutes(1), null, null, null)],
        };

        ScenarioExpectations.LongRunJobFailures(Every5Minutes("Seeker"), runs, start, start.AddHours(1)).ShouldBe(["Seeker"]);
    }

    [Fact]
    public void Long_run_job_with_a_completed_run_passes()
    {
        DateTimeOffset start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Dictionary<string, IReadOnlyList<JobRunSnapshot>> runs = new(StringComparer.Ordinal)
        {
            ["DownloadCleaner"] = [new JobRunSnapshot(Guid.NewGuid(), start.AddMinutes(1), start.AddMinutes(2), "completed", null)],
        };

        ScenarioExpectations.LongRunJobFailures(Every5Minutes("DownloadCleaner"), runs, start, start.AddHours(1)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(24, 12, false)]
    [InlineData(24, 36, false)]
    [InlineData(24, 37, true)]
    [InlineData(0, 60, false)]
    [InlineData(0, 61, true)]
    public void Long_run_job_without_runs_fails_only_when_its_schedule_was_due(int startMinute, int minutes, bool fails)
    {
        DateTimeOffset start = new(2026, 1, 1, 19, startMinute, 0, TimeSpan.Zero);
        Dictionary<string, TimeSpan> intervals = new() { ["DownloadCleaner"] = TimeSpan.FromHours(1) };

        IReadOnlyList<string> failed = ScenarioExpectations.LongRunJobFailures(
            intervals, new Dictionary<string, IReadOnlyList<JobRunSnapshot>>(), start, start.AddMinutes(minutes));

        failed.ShouldBe(fails ? ["DownloadCleaner"] : []);
    }

    private static Dictionary<string, TimeSpan> Every5Minutes(params string[] jobTypes)
    {
        return jobTypes.ToDictionary(jobType => jobType, _ => TimeSpan.FromMinutes(5));
    }

    [Fact]
    public void A_job_that_strikes_nothing_fails_the_strike_expectation()
    {
        ScenarioExpectations.StrikesMatch(0, 5).ShouldBeFalse();
        ScenarioExpectations.StrikesMatch(5, 5).ShouldBeTrue();
        ScenarioExpectations.StrikesMatch(5, 0).ShouldBeFalse();
        ScenarioExpectations.StrikesMatch(4, 5).ShouldBeFalse();
    }
}
