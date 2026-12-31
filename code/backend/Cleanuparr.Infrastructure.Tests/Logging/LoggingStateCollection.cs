using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Logging;

/// <summary>
/// Keeps tests that change the log path, the log level or the console apart from the parallel ones.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LoggingStateCollection
{
    public const string Name = "LoggingState";
}
