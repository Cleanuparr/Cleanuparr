using Cleanuparr.StressTests.Driver;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class JobRunWaitPolicyTests
{
    private static readonly DateTimeOffset TriggeredAt = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan NoStartGrace = TimeSpan.FromSeconds(30);

    [Fact]
    public void Fast_completed_run_is_detected_without_waiting_for_grace()
    {
        JobRunSnapshot run = new(Guid.NewGuid(), TriggeredAt.AddMilliseconds(10), TriggeredAt.AddMilliseconds(200), "completed", null);

        JobRunWaitState state = JobRunWaitPolicy.Evaluate(run, null, TriggeredAt, TimeSpan.FromSeconds(1), MaxWait, NoStartGrace);

        state.ShouldBe(JobRunWaitState.Completed);
    }

    [Fact]
    public void Failed_run_is_reported()
    {
        JobRunSnapshot run = new(Guid.NewGuid(), TriggeredAt, TriggeredAt.AddMilliseconds(50), "failed", "boom");

        JobRunWaitState state = JobRunWaitPolicy.Evaluate(run, null, TriggeredAt, TimeSpan.FromSeconds(1), MaxWait, NoStartGrace);

        state.ShouldBe(JobRunWaitState.Failed);
    }

    [Fact]
    public void Run_that_never_starts_fails_after_grace()
    {
        JobRunSnapshot previous = new(Guid.NewGuid(), TriggeredAt.AddMinutes(-5), TriggeredAt.AddMinutes(-4), "completed", null);

        JobRunWaitState waiting = JobRunWaitPolicy.Evaluate(previous, previous.Id, TriggeredAt, TimeSpan.FromSeconds(10), MaxWait, NoStartGrace);
        JobRunWaitState failed = JobRunWaitPolicy.Evaluate(previous, previous.Id, TriggeredAt, TimeSpan.FromSeconds(31), MaxWait, NoStartGrace);

        waiting.ShouldBe(JobRunWaitState.Waiting);
        failed.ShouldBe(JobRunWaitState.NeverStarted);
    }

    [Fact]
    public void Running_job_times_out_at_max_wait()
    {
        JobRunSnapshot run = new(Guid.NewGuid(), TriggeredAt, null, null, null);

        JobRunWaitState waiting = JobRunWaitPolicy.Evaluate(run, null, TriggeredAt, TimeSpan.FromMinutes(1), MaxWait, NoStartGrace);
        JobRunWaitState timedOut = JobRunWaitPolicy.Evaluate(run, null, TriggeredAt, TimeSpan.FromMinutes(31), MaxWait, NoStartGrace);

        waiting.ShouldBe(JobRunWaitState.Waiting);
        timedOut.ShouldBe(JobRunWaitState.TimedOut);
    }
}
