using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Cleanuparr.Domain.Exceptions;

namespace Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;

/// <summary>
/// Per-download-client configuration for the orphaned files scanner.
/// </summary>
public sealed record OrphanedFilesConfig : IConfig
{
    private static readonly char[] PathSeparators = ['\\', '/'];

    /// <summary>
    /// Unique identifier for this config row.
    /// </summary>
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Owning download client identifier.
    /// </summary>
    public Guid DownloadClientConfigId { get; set; }

    /// <summary>
    /// Navigation back to the owning download client.
    /// </summary>
    public DownloadClientConfig DownloadClientConfig { get; set; } = null!;

    /// <summary>
    /// Whether the orphaned files scanner is enabled for this client.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Absolute paths to scan for orphaned files. Each top-level entry is
    /// checked against the client's active torrents.
    /// </summary>
    public List<string> ScanDirectories { get; set; } = [];

    /// <summary>
    /// Destination directory where orphaned entries are moved.
    /// </summary>
    [Required]
    public string OrphanedDirectory { get; set; } = string.Empty;

    /// <summary>
    /// Glob patterns that exclude entries from being treated as orphaned
    /// (e.g. "*.nfo", ".DS_Store").
    /// </summary>
    public List<string> ExcludePatterns { get; set; } = [];

    /// <summary>
    /// Minimum age in hours an entry must have before it can be considered
    /// orphaned. Protects in-flight downloads that the client has not yet
    /// registered as a torrent. Set to 0 to disable the age check.
    /// </summary>
    [Range(0, int.MaxValue)]
    public int MinFileAgeHours { get; set; } = 24;

    /// <summary>
    /// If set, entries in <see cref="OrphanedDirectory"/> older than this many
    /// hours are permanently deleted. Null leaves them indefinitely.
    /// </summary>
    [Range(1, int.MaxValue)]
    public int? PurgeAfterHours { get; set; }

    /// <summary>
    /// Self-validation with no cross-client checks.
    /// </summary>
    public void Validate() => Validate([], []);

    /// <summary>
    /// Validates this config and ensures its scan/orphaned paths do not
    /// overlap with any sibling client's orphaned-files config or another
    /// client's download directory target.
    /// </summary>
    public void Validate(
        IReadOnlyList<OrphanedFilesConfig> siblings,
        IReadOnlyList<DownloadClientConfig>? otherDownloadClients = null)
    {
        otherDownloadClients ??= [];

        if (!Enabled)
        {
            return;
        }

        if (ScanDirectories.Count == 0)
        {
            throw new CustomValidationException("At least one scan directory is required when orphaned files cleanup is enabled for this client");
        }

        if (string.IsNullOrWhiteSpace(OrphanedDirectory))
        {
            throw new CustomValidationException("Orphaned directory is required when orphaned files cleanup is enabled for this client");
        }

        string? pathError = GetPathError();
        if (pathError is not null)
        {
            throw new CustomValidationException(pathError);
        }

        foreach (var scanDir in ScanDirectories)
        {
            var normalized = NormalizePath(scanDir);

            foreach (var sibling in siblings)
            {
                foreach (var otherScanDir in sibling.ScanDirectories)
                {
                    CheckOverlap(normalized, NormalizePath(otherScanDir), "scan directory", "another client's scan directory");
                }

                if (!string.IsNullOrWhiteSpace(sibling.OrphanedDirectory))
                {
                    CheckOverlap(normalized, NormalizePath(sibling.OrphanedDirectory), "scan directory", "another client's orphaned directory");
                }
            }

            foreach (var otherClient in otherDownloadClients)
            {
                if (!string.IsNullOrWhiteSpace(otherClient.DownloadDirectoryTarget))
                {
                    CheckOverlap(normalized, NormalizePath(otherClient.DownloadDirectoryTarget), "scan directory", $"another client's download directory ({otherClient.Name})");
                }
            }
        }

        var normalizedOrphaned = NormalizePath(OrphanedDirectory);
        var sep = Path.DirectorySeparatorChar.ToString();

        foreach (var scanDir in ScanDirectories)
        {
            var normalizedScan = NormalizePath(scanDir);

            if (string.Equals(normalizedScan, normalizedOrphaned, StringComparison.OrdinalIgnoreCase))
            {
                throw new CustomValidationException(
                    $"Orphaned directory '{normalizedOrphaned}' cannot equal scan directory '{normalizedScan}'.");
            }

            if (normalizedScan.StartsWith(normalizedOrphaned + sep, StringComparison.OrdinalIgnoreCase))
            {
                throw new CustomValidationException(
                    $"Orphaned directory '{normalizedOrphaned}' cannot be an ancestor of scan directory '{normalizedScan}'.");
            }
        }

        foreach (var sibling in siblings)
        {
            foreach (var otherScanDir in sibling.ScanDirectories)
            {
                CheckOverlap(normalizedOrphaned, NormalizePath(otherScanDir), "orphaned directory", "another client's scan directory");
            }

            if (!string.IsNullOrWhiteSpace(sibling.OrphanedDirectory))
            {
                CheckOverlap(normalizedOrphaned, NormalizePath(sibling.OrphanedDirectory), "orphaned directory", "another client's orphaned directory");
            }
        }

        foreach (var otherClient in otherDownloadClients)
        {
            if (!string.IsNullOrWhiteSpace(otherClient.DownloadDirectoryTarget))
            {
                CheckOverlap(normalizedOrphaned, NormalizePath(otherClient.DownloadDirectoryTarget), "orphaned directory", $"another client's download directory ({otherClient.Name})");
            }
        }
    }

    /// <summary>
    /// Returns the first error found in the configured scan or orphaned paths, or null when all paths are safe to use.
    /// </summary>
    public string? GetPathError()
    {
        foreach (string scanDir in ScanDirectories)
        {
            string? error = GetPathError(scanDir, "Scan directory");
            if (error is not null)
            {
                return error;
            }
        }

        if (string.IsNullOrWhiteSpace(OrphanedDirectory))
        {
            return null;
        }

        return GetPathError(OrphanedDirectory, "Orphaned directory");
    }

    /// <summary>
    /// Returns the validation error for a configured path, or null when the path is safe to use.
    /// </summary>
    public static string? GetPathError(string path, string label)
    {
        if (path.Contains('\0'))
        {
            return $"{label} cannot contain null characters";
        }

        if (!Path.IsPathFullyQualified(path))
        {
            return $"{label} '{path}' must be an absolute path";
        }

        if (path.Split(PathSeparators).Contains(".."))
        {
            return $"{label} '{path}' cannot contain '..'";
        }

        string fullPath = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(fullPath);
        if (root is not null
            && string.Equals(fullPath.TrimEnd(PathSeparators), root.TrimEnd(PathSeparators), StringComparison.OrdinalIgnoreCase))
        {
            return $"{label} '{path}' cannot be the root folder";
        }

        return null;
    }

    private static void CheckOverlap(string a, string b, string aLabel, string bLabel)
    {
        var sep = Path.DirectorySeparatorChar.ToString();

        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
            || a.StartsWith(b + sep, StringComparison.OrdinalIgnoreCase)
            || b.StartsWith(a + sep, StringComparison.OrdinalIgnoreCase))
        {
            throw new CustomValidationException(
                $"Path overlap detected: {aLabel} '{a}' overlaps with {bLabel} '{b}'. Scan directories and orphaned directories must not overlap across clients.");
        }
    }

    private static string NormalizePath(string path) =>
        string.Join(Path.DirectorySeparatorChar, path.Split(['\\', '/']))
            .TrimEnd(Path.DirectorySeparatorChar);
}
