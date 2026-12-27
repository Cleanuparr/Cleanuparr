namespace Cleanuparr.StressTests.Driver;

public sealed record JobRunSnapshot(
    Guid Id,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    string? Status,
    string? ErrorMessage);
