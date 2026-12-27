using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.HealthCheck;
using Cleanuparr.Infrastructure.Extensions;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Http;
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
            _logger.LogTrace("File path to delete not found: {path}", path);

            if (failOnNotFound)
            {
                return false;
            }

            return true;
        }

        if (!TryGetDeletionPath(path, out string fullPath) || IsProtectedPath(fullPath))
        {
            _logger.LogError("Refusing to delete protected path: {Path}", path);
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
                _logger.LogError(ex, "Failed to delete directory: {path}", fullPath);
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
                _logger.LogError(ex, "Failed to delete file: {path}", fullPath);
                return false;
            }
        }

        _logger.LogTrace("File path to delete not found: {path}", fullPath);

        if (failOnNotFound)
        {
            return false;
        }

        return true;
    }

    private static bool TryGetDeletionPath(string path, out string fullPath)
    {
        fullPath = path;

        if (!Path.IsPathFullyQualified(path))
        {
            return false;
        }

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

    internal bool IsProtectedPath(string fullPath)
    {
        StringComparison comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        string? root = Path.GetPathRoot(fullPath);

        if (root is not null && string.Equals(fullPath, Path.TrimEndingDirectorySeparator(root), comparison))
        {
            return true;
        }

        string? configPath = TryGetFullPath(ConfigurationPathProvider.GetConfigPath());

        if (configPath is not null && (IsSameOrInside(fullPath, configPath, comparison) || IsSameOrInside(configPath, fullPath, comparison)))
        {
            return true;
        }

        string? applicationPath = TryGetFullPath(AppContext.BaseDirectory);

        if (applicationPath is not null && (IsSameOrInside(fullPath, applicationPath, comparison) || IsSameOrInside(applicationPath, fullPath, comparison)))
        {
            return true;
        }

        string? downloadTarget = TryGetFullPath(_downloadClientConfig.DownloadDirectoryTarget);

        if (downloadTarget is not null && IsSameOrInside(downloadTarget, fullPath, comparison))
        {
            return true;
        }

        return false;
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
