namespace Cleanuparr.Domain.Exceptions;

/// <summary>
/// Thrown when a write is attempted while the run is pinned to dry run.
/// </summary>
public sealed class DryRunViolationException : Exception
{
    public DryRunViolationException(string message) : base(message)
    {
    }

    public DryRunViolationException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
