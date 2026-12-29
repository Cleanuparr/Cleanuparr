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
    public void A_job_that_strikes_nothing_fails_the_strike_expectation()
    {
        ScenarioExpectations.StrikesMatch(0, 5).ShouldBeFalse();
        ScenarioExpectations.StrikesMatch(5, 5).ShouldBeTrue();
        ScenarioExpectations.StrikesMatch(5, 0).ShouldBeFalse();
        ScenarioExpectations.StrikesMatch(4, 5).ShouldBeFalse();
    }
}
