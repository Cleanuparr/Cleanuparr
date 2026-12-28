using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Persistence.Providers;
using Microsoft.Data.Sqlite;
using Shouldly;

namespace Cleanuparr.Api.Tests.Persistence;

public sealed class HostStartupDatabaseFileTests
{
    [Fact]
    public async Task Startup_with_an_empty_users_file_beside_a_populated_one_refuses_before_opening_any_database()
    {
        string configDir = CreateTempConfigDir();
        string dataPath = Path.Combine(configDir, "cleanuparr.db");
        string eventsPath = Path.Combine(configDir, "events.db");
        string usersPath = Path.Combine(configDir, "users.db");

        try
        {
            using (StartupWebApplicationFactory first = new(configDir))
            {
                using HttpClient client = first.CreateClient();
                (await client.GetAsync("/api/auth/status")).StatusCode.ShouldBe(HttpStatusCode.OK);
            }

            SqliteConnection.ClearAllPools();
            long dataLength = new FileInfo(dataPath).Length;
            long eventsLength = new FileInfo(eventsPath).Length;
            bool eventsWalExisted = File.Exists(eventsPath + "-wal");
            dataLength.ShouldBeGreaterThan(0);
            eventsLength.ShouldBeGreaterThan(0);
            File.WriteAllBytes(usersPath, []);

            using StartupWebApplicationFactory second = new(configDir);
            Exception exception = Should.Throw<Exception>(() => second.CreateClient());

            EmptyDatabaseFileException? emptyFile = FindException<EmptyDatabaseFileException>(exception);
            emptyFile.ShouldNotBeNull();
            emptyFile!.Message.ShouldContain(Path.GetFullPath(usersPath));
            emptyFile.Message.ShouldContain("Restore a backup of it, or delete it to start with a new one.");
            emptyFile.Message.ShouldContain("Deleting it opens the account setup again.");
            new FileInfo(usersPath).Length.ShouldBe(0);
            new FileInfo(dataPath).Length.ShouldBe(dataLength);
            new FileInfo(eventsPath).Length.ShouldBe(eventsLength);
            File.Exists(eventsPath + "-wal").ShouldBe(eventsWalExisted);
        }
        finally
        {
            DeleteTempConfigDir(configDir);
        }
    }

    [Fact]
    public async Task Startup_after_deleting_users_db_opens_setup()
    {
        string configDir = CreateTempConfigDir();

        try
        {
            using (StartupWebApplicationFactory first = new(configDir))
            {
                using HttpClient client = first.CreateClient();
                HttpResponseMessage create = await client.PostAsJsonAsync("/api/auth/setup/account", new
                {
                    username = "deletedusersadmin",
                    password = "DeletedUsersPassword123!",
                });
                create.StatusCode.ShouldBe(HttpStatusCode.Created);
                (await client.PostAsJsonAsync("/api/auth/setup/complete", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);

                JsonElement status = await (await client.GetAsync("/api/auth/status")).Content.ReadFromJsonAsync<JsonElement>();
                status.GetProperty("setupCompleted").GetBoolean().ShouldBeTrue();
            }

            SqliteConnection.ClearAllPools();
            DeleteSqliteFiles(Path.Combine(configDir, "users.db"));

            using (StartupWebApplicationFactory second = new(configDir))
            {
                using HttpClient client = second.CreateClient();

                HttpResponseMessage statusResponse = await client.GetAsync("/api/auth/status");
                statusResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
                JsonElement status = await statusResponse.Content.ReadFromJsonAsync<JsonElement>();
                status.GetProperty("setupCompleted").GetBoolean().ShouldBeFalse();
                new FileInfo(Path.Combine(configDir, "users.db")).Length.ShouldBeGreaterThan(0);
            }
        }
        finally
        {
            DeleteTempConfigDir(configDir);
        }
    }

    [Fact]
    public async Task Startup_with_all_three_files_empty_treats_it_as_a_new_install()
    {
        string configDir = CreateTempConfigDir();

        try
        {
            foreach (string name in new[] { "cleanuparr.db", "events.db", "users.db" })
            {
                File.WriteAllBytes(Path.Combine(configDir, name), []);
            }

            using StartupWebApplicationFactory factory = new(configDir);
            using HttpClient client = factory.CreateClient();

            HttpResponseMessage statusResponse = await client.GetAsync("/api/auth/status");
            statusResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
            JsonElement status = await statusResponse.Content.ReadFromJsonAsync<JsonElement>();
            status.GetProperty("setupCompleted").GetBoolean().ShouldBeFalse();
        }
        finally
        {
            DeleteTempConfigDir(configDir);
        }
    }

    private static string CreateTempConfigDir()
    {
        string configDir = Path.Combine(Path.GetTempPath(), $"cleanuparr-host-startup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(configDir);
        return configDir;
    }

    private static void DeleteSqliteFiles(string path)
    {
        foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" })
        {
            string file = path + suffix;
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }
    }

    private static void DeleteTempConfigDir(string configDir)
    {
        if (Directory.Exists(configDir))
        {
            Directory.Delete(configDir, recursive: true);
        }
    }

    private static TException? FindException<TException>(Exception exception)
        where TException : Exception
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is TException match)
            {
                return match;
            }
        }

        return null;
    }
}
