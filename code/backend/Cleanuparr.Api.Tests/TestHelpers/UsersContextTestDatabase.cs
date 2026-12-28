using Cleanuparr.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Cleanuparr.Api.Tests.TestHelpers;

/// <summary>
/// File-backed SQLite database that multiple <see cref="UsersContext"/> instances can share in lock tests.
/// </summary>
public sealed class UsersContextTestDatabase : IDisposable
{
    private readonly string _directory;

    public DbContextOptions<UsersContext> Options { get; }

    public UsersContextTestDatabase()
    {
        _directory = Path.Combine(Path.GetTempPath(), $"cleanuparr-users-lock-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "users.db");
        Options = new DbContextOptionsBuilder<UsersContext>()
            .UseSqlite($"Data Source={path}")
            .Options;

        using UsersContext context = new(Options);
        context.Database.EnsureCreated();
    }

    public UsersContext CreateContext() => new(Options);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory))
        {
            try { Directory.Delete(_directory, recursive: true); } catch { /* best effort cleanup */ }
        }
    }
}
