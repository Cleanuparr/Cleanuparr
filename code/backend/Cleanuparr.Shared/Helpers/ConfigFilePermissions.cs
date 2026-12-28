using Microsoft.Extensions.Logging;

namespace Cleanuparr.Shared.Helpers;

/// <summary>
/// Restricts configuration files to the owner and group on Unix.
/// </summary>
public static class ConfigFilePermissions
{
    private const string DataProtectionKeysDirectoryName = "DataProtection-Keys";

    private const UnixFileMode OtherPermissions =
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private const UnixFileMode OwnerAndGroupPermissions =
        UnixFileMode.UserRead | UnixFileMode.UserWrite |
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite;

    private static readonly string[] ProtectedFileNames =
    [
        ConfigurationPathProvider.ConfigFileName,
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

    /// <summary>
    /// Removes the "other" read, write and execute permissions from the configuration files
    /// and the data protection keys folder. Owner and group permissions stay unchanged.
    /// Failures are logged and skipped.
    /// </summary>
    public static void Restrict(string configPath, ILogger logger)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        foreach (string fileName in ProtectedFileNames)
        {
            RestrictFile(Path.Combine(configPath, fileName), logger);
        }

        RestrictDirectory(Path.Combine(configPath, DataProtectionKeysDirectoryName), logger);
    }

    /// <summary>
    /// Creates file options that create a new file without "other" permissions on Unix.
    /// </summary>
    public static FileStreamOptions CreateNewFileOptions()
    {
        FileStreamOptions options = new()
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.Read,
        };

        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = OwnerAndGroupPermissions;
        }

        return options;
    }

    private static void RestrictFile(string path, ILogger logger)
    {
        try
        {
            FileInfo file = new(path);
            if (!file.Exists || file.LinkTarget is not null)
            {
                return;
            }

            RemoveOtherPermissions(path);
        }
        catch (Exception exception) when (IsPermissionFailure(exception))
        {
            logger.LogWarning(exception, "Failed to restrict permissions | {Path}", path);
        }
    }

    private static void RestrictDirectory(string path, ILogger logger)
    {
        DirectoryInfo directory = new(path);

        try
        {
            if (!directory.Exists || directory.LinkTarget is not null)
            {
                return;
            }
        }
        catch (Exception exception) when (IsPermissionFailure(exception))
        {
            logger.LogWarning(exception, "Failed to restrict permissions | {Path}", path);
            return;
        }

        try
        {
            RemoveOtherPermissions(path);
        }
        catch (Exception exception) when (IsPermissionFailure(exception))
        {
            logger.LogWarning(exception, "Failed to restrict permissions | {Path}", path);
        }

        try
        {
            foreach (FileSystemInfo entry in directory.EnumerateFileSystemInfos())
            {
                if (entry.LinkTarget is not null)
                {
                    continue;
                }

                if (entry is DirectoryInfo entryDirectory)
                {
                    RestrictDirectory(entryDirectory.FullName, logger);
                }
                else
                {
                    RestrictFile(entry.FullName, logger);
                }
            }
        }
        catch (Exception exception) when (IsPermissionFailure(exception))
        {
            logger.LogWarning(exception, "Failed to restrict permissions | {Path}", path);
        }
    }

    private static void RemoveOtherPermissions(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        UnixFileMode mode = File.GetUnixFileMode(path);
        UnixFileMode restrictedMode = mode & ~OtherPermissions;

        if (restrictedMode != mode)
        {
            File.SetUnixFileMode(path, restrictedMode);
        }
    }

    private static bool IsPermissionFailure(Exception exception) =>
        exception is UnauthorizedAccessException or IOException or NotSupportedException;
}
