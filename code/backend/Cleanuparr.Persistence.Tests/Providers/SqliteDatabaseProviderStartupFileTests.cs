using Cleanuparr.Persistence.Providers;
using Cleanuparr.Shared.Helpers;
using Shouldly;
using Xunit;

namespace Cleanuparr.Persistence.Tests.Providers;

[Collection("ConfigPathState")]
public sealed class SqliteDatabaseProviderStartupFileTests : IDisposable
{
    private const string Missing = "missing";
    private const string Empty = "empty";
    private const string Filled = "filled";

    private static readonly string[] DatabaseFileNames = ["cleanuparr.db", "events.db", "users.db"];

    private readonly string _configDir = Path.Combine(Path.GetTempPath(), $"cleanuparr-startup-files-{Guid.NewGuid():N}");
    private readonly string _previousConfigPath = ConfigurationPathProvider.GetConfigPath();
    private readonly SqliteDatabaseProvider _provider = new();

    public SqliteDatabaseProviderStartupFileTests()
    {
        Directory.CreateDirectory(_configDir);
        ConfigurationPathProvider.SetConfigPath(_configDir);
    }

    public void Dispose()
    {
        ConfigurationPathProvider.SetConfigPath(_previousConfigPath);

        if (Directory.Exists(_configDir))
        {
            Directory.Delete(_configDir, recursive: true);
        }
    }

    public static IEnumerable<object[]> AllFileStateCombinations()
    {
        foreach (string data in new[] { Missing, Empty, Filled })
        {
            foreach (string events in new[] { Missing, Empty, Filled })
            {
                foreach (string users in new[] { Missing, Empty, Filled })
                {
                    yield return new object[] { data, events, users };
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(AllFileStateCombinations))]
    public void ValidateStartupFiles_throws_only_for_an_empty_file_beside_a_populated_one(
        string dataState,
        string eventsState,
        string usersState)
    {
        string[] states = [dataState, eventsState, usersState];
        for (int index = 0; index < DatabaseFileNames.Length; index++)
        {
            ApplyState(Path.Combine(_configDir, DatabaseFileNames[index]), states[index]);
        }

        int emptyIndex = Array.IndexOf(states, Empty);
        bool anyFilled = states.Contains(Filled);

        if (emptyIndex < 0 || !anyFilled)
        {
            Should.NotThrow(() => _provider.ValidateStartupFiles());
            return;
        }

        string expectedPath = Path.GetFullPath(Path.Combine(_configDir, DatabaseFileNames[emptyIndex]));
        EmptyDatabaseFileException exception = Should.Throw<EmptyDatabaseFileException>(() => _provider.ValidateStartupFiles());

        exception.Message.ShouldContain(expectedPath);
        exception.Message.ShouldContain("Restore a backup of it, or delete it to start with a new one.");
        if (emptyIndex == 2)
        {
            exception.Message.ShouldContain("Deleting it opens the account setup again.");
        }
        else
        {
            exception.Message.ShouldNotContain("Deleting it opens the account setup again.");
        }
    }

    [Fact]
    public void ValidateStartupFiles_allows_a_missing_users_file_beside_populated_databases()
    {
        File.WriteAllBytes(Path.Combine(_configDir, "cleanuparr.db"), [1]);
        File.WriteAllBytes(Path.Combine(_configDir, "events.db"), [1]);

        Should.NotThrow(() => _provider.ValidateStartupFiles());
    }

    private static void ApplyState(string path, string state)
    {
        switch (state)
        {
            case Missing:
                return;
            case Empty:
                File.WriteAllBytes(path, []);
                return;
            case Filled:
                File.WriteAllBytes(path, [1, 2, 3]);
                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(state), state, null);
        }
    }
}
