using Cleanuparr.StressTests.Driver;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class LongRunPageRoundTests
{
    [Fact]
    public void One_minute_long_run_runs_its_first_page_round_at_the_end()
    {
        StressDriver.IsPageRoundDue(60_000, 60_000, 60_000).ShouldBeTrue();
        StressDriver.IsPageRoundDue(59_999, 60_000, 60_000).ShouldBeFalse();
    }

    [Fact]
    public void Page_rounds_are_not_due_past_the_duration()
    {
        StressDriver.IsPageRoundDue(60_000, 120_000, 60_000).ShouldBeFalse();
        StressDriver.IsPageRoundDue(60_000, 60_000, 120_000).ShouldBeTrue();
    }
}
