namespace Cleanuparr.StressTests.Driver;

public static class JobRunWaitPolicy
{
    public static JobRunWaitState Evaluate(
        JobRunSnapshot? latest,
        Guid? baselineId,
        DateTimeOffset triggeredAt,
        TimeSpan elapsed,
        TimeSpan maxWait,
        TimeSpan noStartGrace)
    {
        bool isNewRun = latest is not null
            && latest.Id != baselineId
            && latest.StartedAt >= triggeredAt.AddSeconds(-2);

        if (isNewRun && latest!.CompletedAt is not null)
        {
            return string.Equals(latest.Status, "failed", StringComparison.OrdinalIgnoreCase)
                ? JobRunWaitState.Failed
                : JobRunWaitState.Completed;
        }

        if (elapsed > maxWait)
        {
            return JobRunWaitState.TimedOut;
        }

        if (!isNewRun && elapsed > noStartGrace)
        {
            return JobRunWaitState.NeverStarted;
        }

        return JobRunWaitState.Waiting;
    }
}
