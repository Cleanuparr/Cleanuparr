using System.IO.Enumeration;
using Cleanuparr.Domain.Entities;
using Cleanuparr.Infrastructure.Events.Interfaces;
using Cleanuparr.Infrastructure.Extensions;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;

/// <inheritdoc cref="IOrphanedFilesCleanupService" />
public sealed class OrphanedFilesCleanupService : IOrphanedFilesCleanupService
{
    private static readonly TimeSpan ListLoadGracePeriod = TimeSpan.FromMinutes(1);

    private readonly ILogger<OrphanedFilesCleanupService> _logger;
    private readonly DataContext _dataContext;
    private readonly TimeProvider _timeProvider;
    private readonly IDryRunInterceptor _dryRunInterceptor;
    private readonly IEventPublisher _eventPublisher;

    internal Action<string, DateTime, bool> SetLastWriteTimeUtc { get; set; } = DefaultSetLastWriteTimeUtc;

    public OrphanedFilesCleanupService(
        ILogger<OrphanedFilesCleanupService> logger,
        DataContext dataContext,
        TimeProvider timeProvider,
        IDryRunInterceptor dryRunInterceptor,
        IEventPublisher eventPublisher)
    {
        _logger = logger;
        _dataContext = dataContext;
        _timeProvider = timeProvider;
        _dryRunInterceptor = dryRunInterceptor;
        _eventPublisher = eventPublisher;
    }

    public async Task ProcessAsync(IReadOnlyList<IDownloadService> downloadServices, CancellationToken cancellationToken)
    {
        HashSet<Guid> activeClientIds = downloadServices.Select(s => s.ClientConfig.Id).ToHashSet();

        if (activeClientIds.Count is 0)
        {
            _logger.LogWarning("Skipping orphaned-files scan because no download services are available");
            return;
        }

        List<OrphanedFilesConfig> orphanedFilesConfigs = await _dataContext.OrphanedFilesConfigs
            .AsNoTracking()
            .Include(x => x.DownloadClientConfig)
            .Where(x => x.Enabled
                        && x.DownloadClientConfig.Enabled
                        && activeClientIds.Contains(x.DownloadClientConfigId))
            .ToListAsync(cancellationToken);

        if (orphanedFilesConfigs.Count is 0)
        {
            _logger.LogDebug("No orphaned files settings have been configured");
            return;
        }

        List<OrphanedFilesConfig> scannableConfigs = new();
        foreach (OrphanedFilesConfig config in orphanedFilesConfigs)
        {
            if (config.ScanDirectories.Count is 0)
            {
                _logger.LogWarning("skip | no scan directories configured for client {name}", config.DownloadClientConfig.Name);
                continue;
            }

            string? pathError = config.GetPathError();
            if (pathError is not null)
            {
                _logger.LogWarning("skip | {Error} | {ClientName}", pathError, config.DownloadClientConfig.Name);
                continue;
            }

            scannableConfigs.Add(config);
        }

        if (scannableConfigs.Count is 0)
        {
            return;
        }

        HashSet<Guid> clientIdsNeedingScan = scannableConfigs
            .Select(x => x.DownloadClientConfigId)
            .ToHashSet();

        DateTimeOffset listLoadStartedAt = _timeProvider.GetUtcNow();

        // Build set of content paths claimed by active torrents across clients that have ScanDirectories configured.
        HashSet<string> claimedPaths = new(StringComparer.OrdinalIgnoreCase);
        HashSet<Guid> skippedClientIds = new();
        HashSet<string> reservedDestinations = new();

        foreach (IDownloadService downloadService in downloadServices)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!clientIdsNeedingScan.Contains(downloadService.ClientConfig.Id))
            {
                continue;
            }

            if (downloadService is not IOrphanClaimsCapable orphanClaimsCapableService)
            {
                skippedClientIds.Add(downloadService.ClientConfig.Id);
                continue;
            }

            bool success = await TryAddClaimedPathsAsync(orphanClaimsCapableService, claimedPaths, cancellationToken);
            if (!success)
            {
                skippedClientIds.Add(downloadService.ClientConfig.Id);
            }
        }

        _logger.LogDebug("{count} claimed paths across all clients", claimedPaths.Count);

        foreach (OrphanedFilesConfig clientConfig in scannableConfigs)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (skippedClientIds.Contains(clientConfig.DownloadClientConfigId))
            {
                _logger.LogWarning("skip | torrents are unavailable | {name}", clientConfig.DownloadClientConfig.Name);
                continue;
            }

            ContextProvider.SetDownloadClient(clientConfig.DownloadClientConfig);

            string normalizedOrphanedDir = Path.GetFullPath(clientConfig.OrphanedDirectory)
                .TrimEnd(Path.DirectorySeparatorChar);

            foreach (string scanDir in clientConfig.ScanDirectories)
            {
                if (!Directory.Exists(scanDir))
                {
                    _logger.LogWarning("Scan directory does not exist: {dir}", scanDir);
                    continue;
                }

                _logger.LogDebug("Scanning {dir}", scanDir);

                try
                {
                    await ProcessDirectoryAsync(scanDir, claimedPaths, reservedDestinations, clientConfig, normalizedOrphanedDir, listLoadStartedAt, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error scanning {dir} for client {name}", scanDir, clientConfig.DownloadClientConfig.Name);
                }
            }

            await PurgeOrphanedDirectoryAsync(clientConfig, cancellationToken);
        }
    }

    private async Task<bool> TryAddClaimedPathsAsync(IOrphanClaimsCapable downloadService, HashSet<string> claimedPaths, CancellationToken cancellationToken)
    {
        DownloadClientConfig downloadClient = downloadService.ClientConfig;
        IReadOnlyList<string> clientClaimedPaths;
        int torrentCount;

        try
        {
            List<IDownloadItem> torrents = await downloadService.GetAllDownloadsLite().WaitAsync(cancellationToken);
            torrentCount = torrents.Count;

            if (torrentCount is 0)
            {
                _logger.LogInformation("No torrents found in the download client | {Name}", downloadClient.Name);
            }

            clientClaimedPaths = await BuildClaimedPathsAsync(downloadService, torrents, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get torrents | {Name}", downloadClient.Name);
            return false;
        }

        foreach (string claimedPath in clientClaimedPaths)
        {
            claimedPaths.Add(claimedPath);
        }

        _logger.LogDebug("Loaded {Count} torrents | {Name}", torrentCount, downloadClient.Name);
        return true;
    }

    private async Task<IReadOnlyList<string>> BuildClaimedPathsAsync(IOrphanClaimsCapable downloadService, IReadOnlyList<IDownloadItem> downloads, CancellationToken cancellationToken)
    {
        HashSet<string> claimed = new(StringComparer.OrdinalIgnoreCase);

        if (downloadService is IFileListingCapable fileListingService)
        {
            foreach (IDownloadItem torrent in downloads)
            {
                cancellationToken.ThrowIfCancellationRequested();

                IReadOnlyCollection<string> relativeFilePaths;
                try
                {
                    relativeFilePaths = await fileListingService.GetRelativeFilePathsAsync(torrent).WaitAsync(cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "failed to resolve files, falling back to name | {Name}", torrent.Name);
                    relativeFilePaths = [];
                }

                foreach (string path in BuildClaimedPaths(downloadService.ClientConfig, torrent, relativeFilePaths))
                {
                    claimed.Add(path);
                }
            }
        }

        if (downloadService is IClientClaimedPathsCapable clientClaimsService)
        {
            foreach (string path in await clientClaimsService.GetClientClaimedPathsAsync(downloads).WaitAsync(cancellationToken))
            {
                claimed.Add(path);
            }
        }

        return claimed.ToList();
    }

    /// <summary>
    /// The top-level entries a download occupies.
    /// </summary>
    private static List<string> BuildClaimedPaths(DownloadClientConfig downloadClient, IDownloadItem torrent, IReadOnlyCollection<string> relativeFilePaths)
    {
        List<string> claimed = [];
        if (string.IsNullOrEmpty(torrent.SavePath))
        {
            return claimed;
        }

        claimed.Add(downloadClient.RemapAndTrim(torrent.SavePath));

        IReadOnlyCollection<string> sources = relativeFilePaths;
        if (sources.Count == 0 && !string.IsNullOrEmpty(torrent.Name))
        {
            sources = [torrent.Name];
        }

        foreach (string relativePath in sources)
        {
            string firstSegment = FirstSegment(relativePath);
            if (!string.IsNullOrEmpty(firstSegment))
            {
                claimed.Add(downloadClient.RemapAndTrim(Path.Combine(torrent.SavePath, firstSegment)));
            }
        }

        return claimed;
    }

    private static string FirstSegment(string relativePath)
    {
        string[] parts = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? parts[0] : string.Empty;
    }

    private async Task ProcessDirectoryAsync(
        string directory,
        HashSet<string> claimedPaths,
        HashSet<string> reservedDestinations,
        OrphanedFilesConfig clientConfig,
        string normalizedOrphanedDir,
        DateTimeOffset listLoadStartedAt,
        CancellationToken cancellationToken)
    {
        foreach (string filePath in Directory.EnumerateFileSystemEntries(directory, "*", new EnumerationOptions { RecurseSubdirectories = false }))
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                string normalizedPath = Path.GetFullPath(filePath).TrimEnd(Path.DirectorySeparatorChar);

                // Skip reparse points (symlinks/junctions)
                if ((File.GetAttributes(normalizedPath) & FileAttributes.ReparsePoint) != 0)
                {
                    _logger.LogWarning("skip | reparse point | {path}", normalizedPath);
                    continue;
                }

                if (normalizedPath.Equals(normalizedOrphanedDir, StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogDebug("skip | orphaned directory itself | {path}", normalizedPath);
                    continue;
                }

                if (claimedPaths.Contains(normalizedPath))
                {
                    _logger.LogDebug("skip | claimed by torrent | {path}", normalizedPath);
                    continue;
                }

                if (HoldsClaimedPath(normalizedPath, claimedPaths))
                {
                    _logger.LogDebug("skip | holds claimed path | {Path}", normalizedPath);
                    continue;
                }

                string entryName = Path.GetFileName(normalizedPath);
                if (clientConfig.ExcludePatterns.Any(pattern => FileSystemName.MatchesSimpleExpression(pattern, entryName, ignoreCase: true)))
                {
                    _logger.LogDebug("skip | excluded by pattern | {path}", normalizedPath);
                    continue;
                }

                DateTimeOffset mostRecent = GetMostRecentTimestamp(normalizedPath);
                DateTimeOffset graceCutoff = listLoadStartedAt - ListLoadGracePeriod;

                if (mostRecent > graceCutoff)
                {
                    double ageMinutes = (listLoadStartedAt - mostRecent).TotalMinutes;
                    _logger.LogDebug(
                        "skip | too recent ({Age:F1}m < {Min}m) | {Path}",
                        ageMinutes, ListLoadGracePeriod.TotalMinutes, normalizedPath);
                    continue;
                }

                if (clientConfig.MinFileAgeHours > 0)
                {
                    double ageHours = (_timeProvider.GetUtcNow() - mostRecent).TotalHours;

                    if (ageHours < clientConfig.MinFileAgeHours)
                    {
                        _logger.LogDebug(
                            "skip | too recent ({Age:F1}h < {Min}h) | {Path}",
                            ageHours, clientConfig.MinFileAgeHours, normalizedPath);
                        continue;
                    }
                }

                _logger.LogInformation("orphaned entry found | {path}", normalizedPath);

                string capturedEntry = normalizedPath;
                string destination = ResolveDestination(capturedEntry, normalizedOrphanedDir, reservedDestinations);
                // Dry run skips the action, so the simulated move still publishes.
                bool shouldPublishMoved = true;
                _dryRunInterceptor.Intercept(() => shouldPublishMoved = MoveToOrphanedDirectory(capturedEntry, destination));
                if (shouldPublishMoved)
                {
                    await PublishMovedAsync(capturedEntry, destination);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to handle orphaned entry: {path}", filePath);
            }
        }
    }

    private static DateTimeOffset GetMostRecentTimestamp(string path)
    {
        DateTimeOffset lastWrite = File.GetLastWriteTimeUtc(path);
        DateTimeOffset created = File.GetCreationTimeUtc(path);
        return lastWrite > created ? lastWrite : created;
    }

    /// <summary>
    /// Whether any claimed path lives inside the entry, which makes the entry an ancestor to keep.
    /// </summary>
    private static bool HoldsClaimedPath(string entry, HashSet<string> claimedPaths)
    {
        string prefix = entry + Path.DirectorySeparatorChar;
        return claimedPaths.Any(claimedPath => claimedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    private string ResolveDestination(string path, string orphanedDirectory, HashSet<string> reservedDestinations)
    {
        string entryName = Path.GetFileName(path);
        string destination = Path.Combine(orphanedDirectory, entryName);

        if (IsTaken(destination))
        {
            const int maxAttempts = 100;
            string timestamp = _timeProvider.GetUtcNow().ToString("yyyyMMddHHmmss");
            destination = Path.Combine(orphanedDirectory, $"{entryName}_{timestamp}");

            int counter = 1;
            while (IsTaken(destination))
            {
                if (counter > maxAttempts)
                {
                    throw new InvalidOperationException($"Could not find a free destination name for orphaned entry after {maxAttempts} attempts: {path}");
                }

                destination = Path.Combine(orphanedDirectory, $"{entryName}_{timestamp}_{counter}");
                counter++;
            }
        }

        reservedDestinations.Add(destination);
        return destination;

        // Dry run moves nothing, so Path.Exists alone would hand out the same name twice.
        bool IsTaken(string candidate) => Path.Exists(candidate) || reservedDestinations.Contains(candidate);
    }

    private bool MoveToOrphanedDirectory(string path, string destination)
    {
        DryRunGuard.ThrowIfDryRun();
        DateTimeOffset now = _timeProvider.GetUtcNow();
        bool isDirectory = Directory.Exists(path);
        DateTime originalWriteTimeUtc = GetLastWriteTimeUtc(path, isDirectory);

        try
        {
            SetLastWriteTimeUtc(path, now.UtcDateTime, isDirectory);
        }
        catch (UnauthorizedAccessException exception)
        {
            _logger.LogWarning(
                exception,
                "skip | cannot change the date of {Path} | Cleanuparr needs permission to reset its age",
                path);
            return false;
        }

        DateTime resetWriteTimeUtc = GetLastWriteTimeUtc(path, isDirectory);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

            if (isDirectory)
            {
                MoveDirectory(path, destination);
            }
            else
            {
                File.Move(path, destination);
            }
        }
        catch
        {
            RestoreLastWriteTime(path, resetWriteTimeUtc, originalWriteTimeUtc, isDirectory);
            throw;
        }

        _logger.LogInformation("orphaned entry moved | {source} -> {dest}", path, destination);
        return true;
    }

    internal void RestoreLastWriteTime(string path, DateTime resetWriteTimeUtc, DateTime originalWriteTimeUtc, bool isDirectory)
    {
        try
        {
            // Another date means something wrote to the entry in the meantime, so it is recent.
            if (GetLastWriteTimeUtc(path, isDirectory) == resetWriteTimeUtc)
            {
                SetLastWriteTimeUtc(path, originalWriteTimeUtc, isDirectory);
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Failed to restore the date of {Path} after a failed move", path);
        }
    }

    private static DateTime GetLastWriteTimeUtc(string path, bool isDirectory)
    {
        return isDirectory ? Directory.GetLastWriteTimeUtc(path) : File.GetLastWriteTimeUtc(path);
    }

    private static void DefaultSetLastWriteTimeUtc(string path, DateTime lastWriteTimeUtc, bool isDirectory)
    {
        if (isDirectory)
        {
            Directory.SetLastWriteTimeUtc(path, lastWriteTimeUtc);
        }
        else
        {
            File.SetLastWriteTimeUtc(path, lastWriteTimeUtc);
        }
    }

    private void MoveDirectory(string source, string destination)
    {
        try
        {
            Directory.Move(source, destination);
            return;
        }
        catch (IOException exception)
        {
            _logger.LogDebug(
                exception,
                "Failed to move the directory, falling back to copy and delete | {source} -> {dest}",
                source, destination);
        }

        MoveDirectoryByCopy(source, destination);
    }

    internal static void MoveDirectoryByCopy(string source, string destination)
    {
        if (Path.Exists(destination))
        {
            throw new IOException($"The destination already exists: {destination}");
        }

        // Nothing else writes to this name, so a failed copy can be deleted safely.
        string temporaryDestination = $"{destination}.partial-{Guid.NewGuid():N}";

        try
        {
            CopyDirectory(source, temporaryDestination);
            Directory.Move(temporaryDestination, destination);
        }
        catch
        {
            DeletePartialCopy(temporaryDestination);
            throw;
        }

        // A failure here can leave the copy as the only complete version, so the copy stays.
        Directory.Delete(source, recursive: true);
    }

    private static void DeletePartialCopy(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The caller rethrows the copy failure, which matters more.
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);

        DirectoryInfo sourceInfo = new(source);
        foreach (FileSystemInfo entry in sourceInfo.EnumerateFileSystemInfos())
        {
            string destinationPath = Path.Combine(destination, entry.Name);

            if (entry.LinkTarget is not null)
            {
                if (entry is DirectoryInfo)
                {
                    Directory.CreateSymbolicLink(destinationPath, entry.LinkTarget);
                }
                else
                {
                    File.CreateSymbolicLink(destinationPath, entry.LinkTarget);
                }

                continue;
            }

            if (entry is DirectoryInfo)
            {
                CopyDirectory(entry.FullName, destinationPath);
            }
            else
            {
                File.Copy(entry.FullName, destinationPath);
            }
        }
    }

    private async Task PurgeOrphanedDirectoryAsync(OrphanedFilesConfig clientConfig, CancellationToken cancellationToken)
    {
        if (!clientConfig.PurgeAfterHours.HasValue)
        {
            return;
        }

        if (!Directory.Exists(clientConfig.OrphanedDirectory))
        {
            return;
        }

        DateTimeOffset cutoff = _timeProvider.GetUtcNow().AddHours(-clientConfig.PurgeAfterHours.Value);

        foreach (string filePath in Directory.EnumerateFileSystemEntries(clientConfig.OrphanedDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();

            DateTimeOffset lastWrite = File.GetLastWriteTimeUtc(filePath);
            if (lastWrite > cutoff)
            {
                continue;
            }

            string capturedPath = filePath;
            int hours = clientConfig.PurgeAfterHours.Value;

            try
            {
                _dryRunInterceptor.Intercept(() => DeleteOrphanedEntry(capturedPath, hours));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to purge orphaned entry: {path}", filePath);
                continue;
            }

            await PublishPurgedAsync(capturedPath, hours);
        }
    }

    private void DeleteOrphanedEntry(string path, int purgeAfterHours)
    {
        DryRunGuard.ThrowIfDryRun();
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
        else
        {
            File.Delete(path);
        }

        _logger.LogInformation("Purged old orphaned entry ({PurgeAfterHours}h+) | {Path}", purgeAfterHours, path);
    }

    private async Task PublishMovedAsync(string source, string destination)
    {
        try
        {
            await _eventPublisher.PublishOrphanedFileMoved(source, destination);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to publish orphaned entry moved event: {Path}", source);
        }
    }

    private async Task PublishPurgedAsync(string path, int purgeAfterHours)
    {
        try
        {
            await _eventPublisher.PublishOrphanedFilePurged(path, purgeAfterHours);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to publish orphaned entry purged event: {Path}", path);
        }
    }
}
