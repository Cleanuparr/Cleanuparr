namespace Cleanuparr.Persistence.Providers;

internal sealed class SqliteUpgradeLock : IUpgradeLock
{
    private readonly FileStream _stream;
    private bool _disposed;

    public SqliteUpgradeLock(string filePath, FileStream stream)
    {
        FilePath = filePath;
        _stream = stream;
    }

    public string FilePath { get; }

    public bool IsHeld => !_disposed;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stream.Dispose();
    }
}
