using System.Diagnostics;
using Cleanuparr.Shared.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Utilities;

public sealed class ConfigFilePermissionsTests : IDisposable
{
    private const UnixFileMode OtherPermissions =
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private const UnixFileMode PermissiveFilePermissions =
        UnixFileMode.UserRead | UnixFileMode.UserWrite |
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite;

    private readonly string _configDir = Directory.CreateTempSubdirectory("cleanuparr-permissions-").FullName;
    private readonly ILogger _logger = Substitute.For<ILogger>();

    public void Dispose()
    {
        if (Directory.Exists(_configDir))
        {
            Directory.Delete(_configDir, recursive: true);
        }
    }

    [SkippableFact]
    public void Restrict_clears_other_bits_on_config_files_and_data_protection_keys()
    {
        Skip.If(OperatingSystem.IsWindows(), "Unix permissions are not available on Windows");

        string[] fileNames =
        [
            "cleanuparr.json",
            "jwt-key.bin",
            "plex-client-id.txt",
            "cleanuparr.db",
            "cleanuparr.db-wal",
            "cleanuparr.db-shm",
            "cleanuparr.db-journal",
            "events.db",
            "events.db-wal",
            "events.db-shm",
            "events.db-journal",
            "users.db",
            "users.db-wal",
            "users.db-shm",
            "users.db-journal",
            "upgrade.lock",
        ];

        foreach (string fileName in fileNames)
        {
            CreateFile(fileName, PermissiveFilePermissions);
        }

        UnixFileMode keysDirectoryMode =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        string keysDirectory = Path.Combine(_configDir, "DataProtection-Keys");
        Directory.CreateDirectory(keysDirectory);
        File.SetUnixFileMode(keysDirectory, keysDirectoryMode);

        string keyFile = Path.Combine(keysDirectory, "key-1.xml");
        File.WriteAllText(keyFile, "key");
        File.SetUnixFileMode(keyFile, PermissiveFilePermissions);

        UnixFileMode logsDirectoryMode =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        string logsDirectory = Path.Combine(_configDir, "logs");
        Directory.CreateDirectory(logsDirectory);
        File.SetUnixFileMode(logsDirectory, logsDirectoryMode);

        UnixFileMode configDirectoryMode = File.GetUnixFileMode(_configDir);

        Restrict();

        foreach (string fileName in fileNames)
        {
            File.GetUnixFileMode(Path.Combine(_configDir, fileName)).ShouldBe(PermissiveFilePermissions & ~OtherPermissions);
        }

        File.GetUnixFileMode(keysDirectory).ShouldBe(keysDirectoryMode & ~OtherPermissions);
        File.GetUnixFileMode(keyFile).ShouldBe(PermissiveFilePermissions & ~OtherPermissions);
        File.GetUnixFileMode(_configDir).ShouldBe(configDirectoryMode);
        File.GetUnixFileMode(logsDirectory).ShouldBe(logsDirectoryMode);
        _logger.ReceivedCalls().ShouldBeEmpty();
    }

    [SkippableFact]
    public void Restrict_keeps_owner_and_group_bits()
    {
        Skip.If(OperatingSystem.IsWindows(), "Unix permissions are not available on Windows");

        UnixFileMode mode =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        string path = CreateFile("cleanuparr.json", mode);

        Restrict();

        File.GetUnixFileMode(path).ShouldBe(mode & ~OtherPermissions);
    }

    [SkippableFact]
    public void Restrict_skips_missing_files_without_a_warning()
    {
        Skip.If(OperatingSystem.IsWindows(), "Unix permissions are not available on Windows");

        string existing = CreateFile("cleanuparr.db", PermissiveFilePermissions);

        Restrict();

        File.GetUnixFileMode(existing).ShouldBe(PermissiveFilePermissions & ~OtherPermissions);
        _logger.ReceivedCalls().ShouldBeEmpty();
    }

    [SkippableFact]
    public void Restrict_leaves_symbolic_links_untouched()
    {
        Skip.If(OperatingSystem.IsWindows(), "Creating symlinks requires elevation on Windows");

        string targetFile = Path.Combine(_configDir, "target.txt");
        File.WriteAllText(targetFile, "target");
        File.SetUnixFileMode(targetFile, PermissiveFilePermissions);
        string fileLink = Path.Combine(_configDir, "cleanuparr.json");
        File.CreateSymbolicLink(fileLink, targetFile);

        UnixFileMode directoryMode =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        string targetDirectory = Path.Combine(_configDir, "target-keys");
        Directory.CreateDirectory(targetDirectory);
        File.SetUnixFileMode(targetDirectory, directoryMode);
        string targetKeyFile = Path.Combine(targetDirectory, "key.xml");
        File.WriteAllText(targetKeyFile, "key");
        File.SetUnixFileMode(targetKeyFile, PermissiveFilePermissions);
        string directoryLink = Path.Combine(_configDir, "DataProtection-Keys");
        Directory.CreateSymbolicLink(directoryLink, targetDirectory);

        string regularFile = CreateFile("cleanuparr.db", PermissiveFilePermissions);

        Restrict();

        File.GetUnixFileMode(regularFile).ShouldBe(PermissiveFilePermissions & ~OtherPermissions);
        File.GetUnixFileMode(targetFile).ShouldBe(PermissiveFilePermissions);
        File.GetUnixFileMode(targetDirectory).ShouldBe(directoryMode);
        File.GetUnixFileMode(targetKeyFile).ShouldBe(PermissiveFilePermissions);
        new FileInfo(fileLink).LinkTarget.ShouldNotBeNull();
        new DirectoryInfo(directoryLink).LinkTarget.ShouldNotBeNull();
    }

    [SkippableFact]
    public void Restrict_leaves_targets_of_links_inside_the_keys_folder_untouched()
    {
        Skip.If(OperatingSystem.IsWindows(), "Creating symlinks requires elevation on Windows");

        string keysDirectory = Path.Combine(_configDir, "DataProtection-Keys");
        Directory.CreateDirectory(keysDirectory);
        string keyFile = CreateFile(Path.Combine("DataProtection-Keys", "key.xml"), PermissiveFilePermissions);
        string targetFile = CreateFile("target.txt", PermissiveFilePermissions);
        string targetDirectory = Path.Combine(_configDir, "target-folder");
        Directory.CreateDirectory(targetDirectory);
        string nestedTargetFile = CreateFile(Path.Combine("target-folder", "nested.txt"), PermissiveFilePermissions);
        File.CreateSymbolicLink(Path.Combine(keysDirectory, "file-link"), targetFile);
        Directory.CreateSymbolicLink(Path.Combine(keysDirectory, "folder-link"), targetDirectory);

        Restrict();

        File.GetUnixFileMode(keyFile).ShouldBe(PermissiveFilePermissions & ~OtherPermissions);
        File.GetUnixFileMode(targetFile).ShouldBe(PermissiveFilePermissions);
        File.GetUnixFileMode(nestedTargetFile).ShouldBe(PermissiveFilePermissions);
    }

    [SkippableFact]
    public void Restrict_second_run_changes_nothing()
    {
        Skip.If(OperatingSystem.IsWindows(), "Unix permissions are not available on Windows");

        string path = CreateFile("jwt-key.bin", PermissiveFilePermissions);

        Restrict();
        UnixFileMode firstResult = File.GetUnixFileMode(path);
        Restrict();

        firstResult.ShouldBe(PermissiveFilePermissions & ~OtherPermissions);
        File.GetUnixFileMode(path).ShouldBe(firstResult);
        _logger.ReceivedCalls().ShouldBeEmpty();
    }

    [SkippableFact]
    [Trait("Category", "macOS")]
    public void Restrict_continues_into_entries_when_folder_chmod_fails()
    {
        Skip.IfNot(OperatingSystem.IsMacOS(), "Making a folder chmod fail without root requires macOS file flags");

        UnixFileMode directoryMode =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        string keysDirectory = Path.Combine(_configDir, "DataProtection-Keys");
        Directory.CreateDirectory(keysDirectory);
        File.SetUnixFileMode(keysDirectory, directoryMode);

        string keyFile = Path.Combine(keysDirectory, "key.xml");
        File.WriteAllText(keyFile, "key");
        File.SetUnixFileMode(keyFile, PermissiveFilePermissions);

        string nestedDirectory = Path.Combine(keysDirectory, "nested");
        Directory.CreateDirectory(nestedDirectory);
        File.SetUnixFileMode(nestedDirectory, directoryMode);

        string nestedKeyFile = Path.Combine(nestedDirectory, "nested-key.xml");
        File.WriteAllText(nestedKeyFile, "key");
        File.SetUnixFileMode(nestedKeyFile, PermissiveFilePermissions);

        SetImmutable(nestedDirectory, immutable: true);
        SetImmutable(keysDirectory, immutable: true);
        try
        {
            Restrict();
        }
        finally
        {
            SetImmutable(nestedDirectory, immutable: false);
            SetImmutable(keysDirectory, immutable: false);
        }

        File.GetUnixFileMode(keyFile).ShouldBe(PermissiveFilePermissions & ~OtherPermissions);
        File.GetUnixFileMode(nestedKeyFile).ShouldBe(PermissiveFilePermissions & ~OtherPermissions);
        File.GetUnixFileMode(keysDirectory).ShouldBe(directoryMode);
        File.GetUnixFileMode(nestedDirectory).ShouldBe(directoryMode);

        List<string> warnings = _logger.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == "Log")
            .Where(call => call.GetArguments().Length > 0 && call.GetArguments()[0] is LogLevel.Warning)
            .Select(call => call.GetArguments().Length > 2 ? call.GetArguments()[2]?.ToString() ?? string.Empty : string.Empty)
            .ToList();
        warnings.Count.ShouldBe(2);
        warnings.ShouldContain(message => message.EndsWith(keysDirectory, StringComparison.Ordinal));
        warnings.ShouldContain(message => message.EndsWith(nestedDirectory, StringComparison.Ordinal));
    }

    [SkippableFact]
    public void Restrict_covers_real_sqlite_database_and_its_sidecar_files()
    {
        Skip.If(OperatingSystem.IsWindows(), "Unix permissions are not available on Windows");

        string dbPath = Path.Combine(_configDir, "events.db");
        string walPath = $"{dbPath}-wal";
        string shmPath = $"{dbPath}-shm";
        string connectionString = $"Data Source={dbPath};Pooling=False";

        using (SqliteConnection connection = new(connectionString))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode=WAL;";
            command.ExecuteNonQuery();
            command.CommandText = "CREATE TABLE t (id INTEGER); INSERT INTO t VALUES (1);";
            command.ExecuteNonQuery();

            File.SetUnixFileMode(dbPath, PermissiveFilePermissions);
            File.SetUnixFileMode(walPath, PermissiveFilePermissions);
            File.SetUnixFileMode(shmPath, PermissiveFilePermissions);

            Restrict();

            File.GetUnixFileMode(dbPath).ShouldBe(PermissiveFilePermissions & ~OtherPermissions);
            File.GetUnixFileMode(walPath).ShouldBe(PermissiveFilePermissions & ~OtherPermissions);
            File.GetUnixFileMode(shmPath).ShouldBe(PermissiveFilePermissions & ~OtherPermissions);
        }

        if (File.Exists(walPath))
        {
            File.Delete(walPath);
        }

        if (File.Exists(shmPath))
        {
            File.Delete(shmPath);
        }

        using (SqliteConnection connection = new(connectionString))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "INSERT INTO t VALUES (2);";
            command.ExecuteNonQuery();

            File.Exists(walPath).ShouldBeTrue();
            File.Exists(shmPath).ShouldBeTrue();
            (File.GetUnixFileMode(walPath) & OtherPermissions).ShouldBe(UnixFileMode.None);
            (File.GetUnixFileMode(shmPath) & OtherPermissions).ShouldBe(UnixFileMode.None);
        }
    }

    private static void SetImmutable(string path, bool immutable)
    {
        ProcessStartInfo startInfo = new("/usr/bin/chflags")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        startInfo.ArgumentList.Add(immutable ? "uchg" : "nouchg");
        startInfo.ArgumentList.Add(path);

        using Process process = Process.Start(startInfo)!;
        process.WaitForExit();
        process.ExitCode.ShouldBe(0);
    }

    private string CreateFile(string fileName, UnixFileMode mode)
    {
        string path = Path.Combine(_configDir, fileName);
        File.WriteAllText(path, "content");
        File.SetUnixFileMode(path, mode);
        return path;
    }

    private void Restrict()
    {
        ConfigFilePermissions.Restrict(_configDir, _logger);
    }
}
