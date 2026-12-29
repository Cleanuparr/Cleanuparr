namespace Cleanuparr.StressTests.Driver;

public sealed record HealthWaitResult(DateTimeOffset HealthyAt, bool FirstCheckSucceeded);
