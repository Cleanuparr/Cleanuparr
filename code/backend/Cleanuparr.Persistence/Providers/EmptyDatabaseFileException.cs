namespace Cleanuparr.Persistence.Providers;

/// <summary>
/// Thrown when a SQLite database file exists with zero bytes while another database file holds data.
/// </summary>
public sealed class EmptyDatabaseFileException : InvalidOperationException
{
    public EmptyDatabaseFileException(string message) : base(message)
    {
    }
}
