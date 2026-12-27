namespace Cleanuparr.StressTests.Driver;

public sealed record MemoryTimelinePoint(long TimestampMs, long CurrentBytes, long AnonBytes, long FileBytes, int Run = 1);
