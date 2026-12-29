using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.HealthCheck;
using Cleanuparr.Infrastructure.Extensions;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Http;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Shared.Helpers;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient;

/// <summary>
/// Base download client implementation, shared by every protocol.
/// </summary>
public abstract class DownloadService : IDownloadService
{
    protected readonly ILogger<DownloadService> _logger;
    protected readonly HttpClient _httpClient;
    protected readonly DownloadClientConfig _downloadClientConfig;

    protected DownloadService(
        ILogger<DownloadService> logger,
        IDynamicHttpClientProvider httpClientProvider,
        DownloadClientConfig downloadClientConfig
    )
    {
        _logger = logger;
        _downloadClientConfig = downloadClientConfig;
        _httpClient = httpClientProvider.CreateClient(downloadClientConfig);
    }

    public DownloadClientConfig ClientConfig => _downloadClientConfig;

    protected void SetDownloadClientContext()
    {
        ContextProvider.SetDownloadClient(_downloadClientConfig);
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
    }

    public abstract Task LoginAsync();

    public abstract Task<HealthCheckResult> HealthCheckAsync();

    /// <summary>
    /// Rejects a torrent list that lost any row the client reported.
    /// </summary>
    /// <param name="reportedCount">Rows the client sent.</param>
    /// <param name="usableCount">Rows that survived parsing and filtering.</param>
    /// <exception cref="InvalidOperationException">At least one reported row was unusable.</exception>
    protected void ThrowIfTorrentListCollapsed(int reportedCount, int usableCount)
    {
        if (reportedCount == usableCount)
        {
            return;
        }

        throw new InvalidOperationException($"{_downloadClientConfig.Name} reported {reportedCount} torrents, only {usableCount} usable");
    }

    protected string RemapAndTrim(string path) => _downloadClientConfig.RemapAndTrim(path);

    /// <summary>
    /// Deletes the specified download from the download client.
    /// Each client implementation handles the deletion according to its API requirements.
    /// </summary>
    /// <param name="item">The download item to delete</param>
    /// <param name="deleteSourceFiles">Whether to delete the source files along with the download</param>
    public abstract Task DeleteDownload(IDownloadItem item, bool deleteSourceFiles);

    protected bool TryDeleteFiles(string path, bool failOnNotFound)
    {
        DryRunGuard.ThrowIfDryRun();
        if (string.IsNullOrEmpty(path))
        {
            _logger.LogTrace("File path is null or empty");

            if (failOnNotFound)
            {
                return false;
            }

            return true;
        }

        if (!Directory.Exists(path) && !File.Exists(path))
        {
            _logger.LogTrace("File path to delete not found: {Path}", path);

            if (failOnNotFound)
            {
                return false;
            }

            return true;
        }

        if (IsDeletionRefused(path, out string fullPath))
        {
            return false;
        }

        if (Directory.Exists(fullPath))
        {
            try
            {
                Directory.Delete(fullPath, true);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete directory: {Path}", fullPath);
                return false;
            }
        }

        if (File.Exists(fullPath))
        {
            try
            {
                File.Delete(fullPath);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete file: {Path}", fullPath);
                return false;
            }
        }

        _logger.LogTrace("File path to delete not found: {Path}", fullPath);

        if (failOnNotFound)
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Logs and returns true when the path belongs to a protected folder.
    /// </summary>
    protected bool IsDeletionRefused(string path, out string fullPath)
    {
        if (TryGetDeletionPath(path, out fullPath) && !IsProtectedPath(fullPath, Path.IsPathFullyQualified(path)))
        {
            return false;
        }

        _logger.LogError("Refusing to delete protected path: {Path}", path);
        return true;
    }

    private static bool TryGetDeletionPath(string path, out string fullPath)
    {
        fullPath = path;

        try
        {
            fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal bool IsProtectedPath(string fullPath, bool isFullyQualified = true)
    {
        StringComparison comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!TryResolvePath(fullPath, resolveLastComponent: false, out string resolvedPath))
        {
            return true;
        }

        string[] candidateForms = [fullPath, resolvedPath];

        string? root = Path.GetPathRoot(fullPath);

        if (root is not null)
        {
            string trimmedRoot = Path.TrimEndingDirectorySeparator(root);

            if (candidateForms.Any(path => string.Equals(path, trimmedRoot, comparison)))
            {
                return true;
            }
        }

        if (!TryGetProtectedForms(ConfigurationPathProvider.GetConfigPath(), out string[] configForms)
            || Overlaps(candidateForms, configForms, comparison))
        {
            return true;
        }

        if (!TryGetProtectedForms(_downloadClientConfig.DownloadDirectoryTarget, out string[] targetForms)
            || targetForms.Any(target => candidateForms.Any(path => IsSameOrInside(target, path, comparison))))
        {
            return true;
        }

        bool isInsideTarget = targetForms.Any(target => candidateForms.Any(path => IsStrictlyInside(path, target, comparison)));

        if (!TryGetProtectedForms(AppContext.BaseDirectory, out string[] applicationForms))
        {
            return true;
        }

        // A download folder set up below the application folder holds jobs, one above it holds the application too.
        bool isTargetInsideApplication = targetForms.Any(target => applicationForms.Any(folder => IsStrictlyInside(target, folder, comparison)));

        if (Overlaps(candidateForms, applicationForms, comparison) && !(isInsideTarget && isTargetInsideApplication))
        {
            return true;
        }

        return !isFullyQualified && !isInsideTarget;
    }

    private bool TryGetProtectedForms(string? path, out string[] forms)
    {
        forms = [];

        if (string.IsNullOrWhiteSpace(path))
        {
            return true;
        }

        string? fullPath = TryGetFullPath(path);

        if (fullPath is null || !TryResolvePath(fullPath, resolveLastComponent: true, out string resolvedPath))
        {
            return false;
        }

        forms = [fullPath, resolvedPath];
        return true;
    }

    private static bool Overlaps(string[] candidateForms, string[] protectedForms, StringComparison comparison)
    {
        return candidateForms.Any(candidate => protectedForms.Any(folder =>
            IsSameOrInside(candidate, folder, comparison) || IsSameOrInside(folder, candidate, comparison)));
    }

    private bool TryResolvePath(string fullPath, bool resolveLastComponent, out string resolvedPath)
    {
        resolvedPath = fullPath;
        string? root = Path.GetPathRoot(fullPath);

        if (string.IsNullOrEmpty(root))
        {
            return false;
        }

        try
        {
            List<string> components = SplitPathComponents(fullPath, root);
            string current = root;
            int index = 0;
            int linkResolutions = 0;

            while (index < components.Count)
            {
                string component = components[index];
                bool isLast = index == components.Count - 1;

                if (!resolveLastComponent && isLast)
                {
                    current = Path.Combine(current, component);
                    index++;
                    continue;
                }

                string candidate = Path.Combine(current, component);
                FileSystemInfo? target = TryResolveLink(candidate);

                if (target is null)
                {
                    current = candidate;
                    index++;
                    continue;
                }

                linkResolutions++;

                if (linkResolutions > 64)
                {
                    return false;
                }

                string? targetRoot = Path.GetPathRoot(target.FullName);

                if (string.IsNullOrEmpty(targetRoot))
                {
                    return false;
                }

                List<string> nextComponents = SplitPathComponents(target.FullName, targetRoot);
                nextComponents.AddRange(components.Skip(index + 1));
                current = targetRoot;
                components = nextComponents;
                index = 0;
            }

            resolvedPath = Path.TrimEndingDirectorySeparator(current);
            return true;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not resolve links, deletion refused | {Path}", fullPath);
            return false;
        }
    }

    private static FileSystemInfo? TryResolveLink(string path)
    {
        try
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            return info.ResolveLinkTarget(returnFinalTarget: true);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static List<string> SplitPathComponents(string path, string root)
    {
        return path[root.Length..]
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
            .ToList();
    }

    private static string? TryGetFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool IsStrictlyInside(string path, string folder, StringComparison comparison)
    {
        return !string.Equals(path, folder, comparison) && IsSameOrInside(path, folder, comparison);
    }

    private static bool IsSameOrInside(string path, string folder, StringComparison comparison)
    {
        if (string.Equals(path, folder, comparison))
        {
            return true;
        }

        string prefix = folder.EndsWith(Path.DirectorySeparatorChar)
            ? folder
            : folder + Path.DirectorySeparatorChar;

        return path.StartsWith(prefix, comparison);
    }
}
