using System.Collections.Concurrent;
using Cleanuparr.Domain.Entities.Arr;
using Cleanuparr.Domain.Entities.Arr.ManualImport;
using Cleanuparr.Domain.Entities.Arr.Queue;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Events.Interfaces;
using Cleanuparr.Infrastructure.Features.Arr.Interfaces;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.ItemStriker;
using Cleanuparr.Infrastructure.Helpers;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Cleanuparr.Persistence.Models.Configuration.QueueCleaner;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace Cleanuparr.Infrastructure.Features.Arr.ForceImport;

/// <summary>
/// Asks an arr to import what it blocked, and reports the imports that landed.
/// </summary>
public sealed class ForceImportService : IForceImportService
{
    /// <summary>
    /// How long a first sighting of a transitional block is remembered.
    /// </summary>
    private static readonly TimeSpan SightingWindow = TimeSpan.FromHours(6);

    /// <summary>
    /// How long an instance keeps its pending imports once it stops being polled.
    /// </summary>
    private static readonly TimeSpan PendingWindow = TimeSpan.FromHours(6);

    /// <summary>
    /// How long the tries spent on a download are remembered.
    /// </summary>
    private static readonly TimeSpan TriesWindow = TimeSpan.FromHours(6);

    /// <summary>
    /// How long a download that ran out of tries is left to the strike path.
    /// </summary>
    /// <remarks>
    /// Whatever stopped the arr, a full disk or a bad permission, can be fixed by then.
    /// </remarks>
    private static readonly TimeSpan GaveUpWindow = TimeSpan.FromHours(6);

    /// <summary>
    /// The reasons an arr gives that are safe to force past.
    /// </summary>
    /// <remarks>
    /// The arr wrote the files and only its own bookkeeping stopped the import.
    /// </remarks>
    private static readonly string[] SafeReasons =
    [
        "matched to series by ID",
        "matched to movie by ID",
        "Unable to determine if file is a sample",
    ];

    /// <summary>
    /// The arr's rejection for a sample file, matched exactly so the safe "Unable to determine" reason is not caught.
    /// </summary>
    private const string SampleRejection = "Sample";

    /// <summary>
    /// The bare titles an arr puts above the per-file reasons when some files did not import.
    /// </summary>
    private static readonly string[] PartialImportTitles =
    [
        "One or more episodes expected in this release were not imported or missing from the release",
        "One or more movies expected in this release were not imported or missing",
    ];

    /// <summary>
    /// The commands an arr runs while it moves files.
    /// </summary>
    private static readonly HashSet<string> FileMovingCommands = new(StringComparer.InvariantCultureIgnoreCase)
    {
        "RefreshMonitoredDownloads",
        "ProcessMonitoredDownloads",
        "DownloadedEpisodesScan",
        "DownloadedMoviesScan",
        "ManualImport",
        "RescanSeries",
        "RescanMovie",
        "RenameFiles",
        "RenameSeries",
        "RenameMovie",
    };

    private static readonly HashSet<string> BlockedStates = new(StringComparer.InvariantCultureIgnoreCase)
    {
        "importBlocked",
        "importPending",
        "importFailed",
    };

    /// <summary>
    /// <see cref="ForgetDryRun"/> cancels it to evict every dry-run entry.
    /// </summary>
    private static CancellationTokenSource _dryRunEviction = new();

    private readonly ILogger<ForceImportService> _logger;
    private readonly IMemoryCache _cache;
    private readonly IStriker _striker;
    private readonly IEventPublisher _eventPublisher;
    private readonly TimeProvider _timeProvider;
    private readonly IDryRunInterceptor _dryRunInterceptor;

    public ForceImportService(
        ILogger<ForceImportService> logger,
        IMemoryCache cache,
        IStriker striker,
        IEventPublisher eventPublisher,
        TimeProvider timeProvider,
        IDryRunInterceptor dryRunInterceptor
    )
    {
        _logger = logger;
        _cache = cache;
        _striker = striker;
        _eventPublisher = eventPublisher;
        _timeProvider = timeProvider;
        _dryRunInterceptor = dryRunInterceptor;
    }

    /// <summary>
    /// Evicts the dry-run tries and give-up markers.
    /// Live entries stay.
    /// </summary>
    public static void ForgetDryRun()
    {
        CancellationTokenSource previous = Interlocked.Exchange(ref _dryRunEviction, new CancellationTokenSource());
        previous.Cancel();
    }

    /// <inheritdoc/>
    public async Task<ForceImportOutcome> TryImportAsync(IArrClient arrClient, ArrInstance instance, QueueRecord record)
    {
        FailedImportConfig config = ContextProvider.Get<QueueCleanerConfig>().FailedImport;

        if (!config.ForceImport)
        {
            return ForceImportOutcome.NotApplicable;
        }

        if (!arrClient.SupportsForceImport)
        {
            _logger.LogDebug("skip force import | not supported for {Type} | {Title}", instance.ArrConfig.Type, record.Title);
            return ForceImportOutcome.NotApplicable;
        }

        if (!IsBlockedImport(record) || !EveryReasonIsSafe(record))
        {
            return ForceImportOutcome.NotApplicable;
        }

        if (!arrClient.HasContentId(record))
        {
            // Without a content id there is nothing to match a candidate against.
            _logger.LogDebug("skip force import | item is missing the content id | {Title}", record.Title);
            return ForceImportOutcome.NotApplicable;
        }

        // Read before the dry-run check so a purge during it still evicts this attempt.
        CancellationToken dryRunEvictionToken = _dryRunEviction.Token;

        // Dry run keeps a separate try budget and give-up marker.
        bool isDryRun = await _dryRunInterceptor.IsDryRunEnabled();

        string gaveUpKey = CacheKeys.ForceImportGaveUp(record.DownloadId, instance.Url, isDryRun);

        if (_cache.TryGetValue(gaveUpKey, out DateTimeOffset gaveUpAt) && _timeProvider.GetUtcNow() - gaveUpAt < GaveUpWindow)
        {
            _logger.LogDebug("skip force import | out of tries | {Title}", record.Title);
            return ForceImportOutcome.NotApplicable;
        }

        ConcurrentDictionary<string, PendingForceImport> pending = GetPending(instance);
        string triesKey = CacheKeys.ForceImportTries(record.DownloadId, instance.Url, isDryRun);
        int tries = _cache.TryGetValue(triesKey, out int spent) ? spent : 0;

        if (tries >= config.ForceImportMaxTries)
        {
            SetCacheValue(gaveUpKey, _timeProvider.GetUtcNow(), GaveUpWindow, isDryRun, dryRunEvictionToken);
            _cache.Remove(triesKey);

            _logger.LogInformation("give up force import | {Tries} tries spent | {Title}", tries, record.Title);

            return ForceImportOutcome.NotApplicable;
        }

        if (!WasSeenInAnEarlierRun(instance, record))
        {
            return ForceImportOutcome.Deferred;
        }

        if (await HasImportInFlightAsync(arrClient, instance))
        {
            return ForceImportOutcome.Deferred;
        }

        void SpendTry()
        {
            SetCacheValue(triesKey, tries + 1, TriesWindow, isDryRun, dryRunEvictionToken);
        }

        int importedBefore;

        try
        {
            // The arr keeps history past the download, so only a count that grew proves this import.
            importedBefore = await arrClient.GetImportedCountAsync(instance, record.DownloadId);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "wait for force import | history unavailable | {Title}", record.Title);
            return ForceImportOutcome.Deferred;
        }

        try
        {
            (List<ManualImportFile>? files, ForceImportOutcome? failure) = await BuildFilesAsync(arrClient, instance, record);

            if (files is null)
            {
                return failure!.Value;
            }

            bool sent = await arrClient.ForceImportAsync(instance, files);

            if (!sent)
            {
                if (isDryRun)
                {
                    SpendTry();
                    _logger.LogInformation(
                        "[DRY RUN] would ask the arr to import {Count} file(s) | {Title}",
                        files.Count, record.Title
                    );
                }

                return ForceImportOutcome.Deferred;
            }

            SpendTry();

            pending.AddOrUpdate(
                record.DownloadId,
                _ => new PendingForceImport(record, importedBefore, _timeProvider.GetUtcNow()),
                // A retry keeps the first baseline, so an import the arr has not recorded yet still counts.
                (_, first) => first with { Record = record, AskedAt = _timeProvider.GetUtcNow() }
            );

            _logger.LogInformation(
                "asked the arr to import {Count} file(s) | try {Try} | {Title}",
                files.Count, tries + 1, record.Title
            );
        }
        catch (Exception exception) when (exception is not HttpRequestException { StatusCode: null } and not TaskCanceledException)
        {
            // The arr answered, so the try is spent and the strike path stays reachable.
            SpendTry();

            string prefix = isDryRun ? "[DRY RUN] " : string.Empty;
            _logger.LogError(exception, "{Prefix}force import failed | try {Try} | {Title}", prefix, tries + 1, record.Title);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "wait for force import | the arr was not reached | {Title}", record.Title);
        }

        return ForceImportOutcome.Deferred;
    }

    /// <inheritdoc/>
    public async Task ReconcileAsync(IArrClient arrClient, ArrInstance instance, IReadOnlySet<string> queuedDownloadIds)
    {
        if (!_cache.TryGetValue(CacheKeys.ForceImportPending(instance.Url), out ConcurrentDictionary<string, PendingForceImport>? pending) ||
            pending is null)
        {
            return;
        }

        // A dry run must not consume a live pending import; the next live run reports it.
        if (await _dryRunInterceptor.IsDryRunEnabled())
        {
            return;
        }

        List<KeyValuePair<string, PendingForceImport>> gone = pending
            .Where(entry => !queuedDownloadIds.Contains(entry.Key))
            .ToList();

        foreach ((string downloadId, PendingForceImport attempt) in gone)
        {
            if (!await WasImportedAsync(arrClient, instance, downloadId, attempt))
            {
                continue;
            }

            // Another job can take the download out while the history answers, and that removal is not an import.
            if (!pending.ContainsKey(downloadId))
            {
                continue;
            }

            _logger.LogInformation("force imported | {Title}", attempt.Record.Title);

            // The notification reads the record for its title and its poster.
            ContextProvider.Set(nameof(QueueRecord), attempt.Record);

            await _striker.ResetStrikeAsync(downloadId, attempt.Record.Title, StrikeType.FailedImport);
            await _eventPublisher.PublishForceImported(attempt.Record.Title, downloadId);

            // A throw above leaves the entry for the next run, and both steps survive a repeat.
            pending.TryRemove(downloadId, out _);
        }
    }

    /// <summary>
    /// A download can leave the queue for reasons no one asked for, so the arr has to confirm the import.
    /// </summary>
    private async Task<bool> WasImportedAsync(
        IArrClient arrClient,
        ArrInstance instance,
        string downloadId,
        PendingForceImport attempt
    )
    {
        int importedNow;

        try
        {
            importedNow = await arrClient.GetImportedCountAsync(instance, downloadId);
        }
        catch (Exception exception)
        {
            // Without the history there is no proof either way, so the next run asks again.
            _logger.LogWarning(exception, "wait for force import | history unavailable | {Title}", attempt.Record.Title);
            return false;
        }

        if (importedNow > attempt.ImportedBefore)
        {
            return true;
        }

        if (_timeProvider.GetUtcNow() - attempt.AskedAt < PendingWindow)
        {
            return false;
        }

        _logger.LogInformation("give up force import | the arr never imported it | {Title}", attempt.Record.Title);
        GetPending(instance).TryRemove(downloadId, out _);

        return false;
    }

    /// <summary>
    /// Tags dry-run entries so <see cref="ForgetDryRun"/> can evict them.
    /// </summary>
    /// <remarks>
    /// Pass the token read alongside the dry-run flag.
    /// A fresh read lets a racing purge miss this write.
    /// </remarks>
    private void SetCacheValue(string key, object value, TimeSpan window, bool isDryRun, CancellationToken dryRunEvictionToken)
    {
        MemoryCacheEntryOptions options = new() { AbsoluteExpirationRelativeToNow = window };

        if (isDryRun)
        {
            options.AddExpirationToken(new CancellationChangeToken(dryRunEvictionToken));
        }

        _cache.Set(key, value, options);
    }

    /// <inheritdoc/>
    public void Forget(ArrInstance instance, string downloadId)
    {
        if (!_cache.TryGetValue(CacheKeys.ForceImportPending(instance.Url), out ConcurrentDictionary<string, PendingForceImport>? pending))
        {
            return;
        }

        pending?.TryRemove(downloadId, out _);
    }

    /// <remarks>
    /// The queue cleaner reconciles while another job can forget an entry, so the map is shared.
    /// </remarks>
    private ConcurrentDictionary<string, PendingForceImport> GetPending(ArrInstance instance) =>
        _cache.GetOrCreate(CacheKeys.ForceImportPending(instance.Url), entry =>
        {
            entry.SlidingExpiration = PendingWindow;
            return new ConcurrentDictionary<string, PendingForceImport>(StringComparer.InvariantCultureIgnoreCase);
        })!;

    private static bool IsBlockedImport(QueueRecord record) =>
        record.TrackedDownloadStatus.Equals("warning", StringComparison.InvariantCultureIgnoreCase) &&
        BlockedStates.Contains(record.TrackedDownloadState);

    /// <summary>
    /// One unknown reason means a human has to look at the download.
    /// </summary>
    private bool EveryReasonIsSafe(QueueRecord record)
    {
        List<TrackedDownloadStatusMessage> statuses = record.StatusMessages ?? [];

        if (statuses.Count is 0)
        {
            _logger.LogDebug("skip force import | no status message found | {Title}", record.Title);
            return false;
        }

        // The arr states a block on the whole download as a title with nothing under it.
        // A partial import title only sums up the per-file reasons, so those decide.
        if (!statuses.Any(HasReason) ||
            statuses.Any(status => !HasReason(status) && !IsPartialImportTitle(status.Title)))
        {
            _logger.LogDebug("skip force import | a status message carries no reason | {Title}", record.Title);
            return false;
        }

        List<string> unsafeMessages = statuses
            .SelectMany(status => status.Messages ?? [])
            .Where(message => !string.IsNullOrWhiteSpace(message))
            .Where(message => !IsSafeReason(message) && !IsSampleRejection(message))
            .ToList();

        if (unsafeMessages.Count > 0)
        {
            _logger.LogDebug(
                "skip force import | unexpected reason | {Reasons} | {Title}",
                string.Join("; ", unsafeMessages), record.Title
            );

            return false;
        }

        return true;
    }

    private static bool IsSafeReason(string? reason) =>
        !string.IsNullOrWhiteSpace(reason) &&
        SafeReasons.Any(safe => reason.Contains(safe, StringComparison.InvariantCultureIgnoreCase));

    private static bool HasReason(TrackedDownloadStatusMessage status) =>
        status.Messages?.Any(message => !string.IsNullOrWhiteSpace(message)) is true;

    private static bool IsPartialImportTitle(string? title) =>
        PartialImportTitles.Any(partial => string.Equals(title?.Trim(), partial, StringComparison.OrdinalIgnoreCase));

    private static bool IsSampleRejection(string? reason) =>
        string.Equals(reason?.Trim(), SampleRejection, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The arr's own importer may still pick up a transitional block.
    /// </summary>
    private bool WasSeenInAnEarlierRun(ArrInstance instance, QueueRecord record)
    {
        if (record.TrackedDownloadState.Equals("importBlocked", StringComparison.InvariantCultureIgnoreCase))
        {
            return true;
        }

        string sightingKey = CacheKeys.ForceImportFirstSeen(record.DownloadId, instance.Url);

        if (_cache.TryGetValue(sightingKey, out DateTimeOffset firstSeen) && _timeProvider.GetUtcNow() - firstSeen < SightingWindow)
        {
            return true;
        }

        _cache.Set(sightingKey, _timeProvider.GetUtcNow(), SightingWindow);
        _logger.LogDebug("skip force import | first sighting | {Title}", record.Title);

        return false;
    }

    /// <summary>
    /// A manual import call while the arr moves files reads them mid-move.
    /// </summary>
    private async Task<bool> HasImportInFlightAsync(IArrClient arrClient, ArrInstance instance)
    {
        try
        {
            List<ArrCommandStatus> commands = await arrClient.GetCommandsAsync(instance);

            ArrCommandStatus? running = commands.FirstOrDefault(command =>
                command.Status is ArrCommandState.Queued or ArrCommandState.Started &&
                FileMovingCommands.Contains(command.Name ?? string.Empty));

            if (running is null)
            {
                return false;
            }

            _logger.LogDebug("skip force import | {Command} is {Status} | {Url}", running.Name, running.Status, instance.Url);

            return true;
        }
        catch (Exception exception)
        {
            // Without the command list there is no proof the arr is idle.
            _logger.LogWarning(exception, "skip force import | command list unavailable | {Url}", instance.Url);
            return true;
        }
    }

    /// <returns>The files to import, or null and the outcome that leaves the download alone.</returns>
    private async Task<(List<ManualImportFile>? Files, ForceImportOutcome? Failure)> BuildFilesAsync(
        IArrClient arrClient,
        ArrInstance instance,
        QueueRecord record
    )
    {
        List<ManualImportCandidate> candidates = await arrClient.GetManualImportCandidatesAsync(instance, record.DownloadId);

        if (candidates.Count is 0)
        {
            _logger.LogInformation("skip force import | the arr found no file to import | {Title}", record.Title);
            return (null, ForceImportOutcome.NotApplicable);
        }

        List<ManualImportFile> files = [];

        foreach (ManualImportCandidate candidate in candidates)
        {
            string name = candidate.RelativePath ?? candidate.Path ?? record.Title;

            List<string> blocking = candidate.Rejections
                ?.Select(rejection => rejection.Reason)
                .Where(reason => !IsSafeReason(reason) && !IsSampleRejection(reason))
                .Select(reason => reason!)
                .ToList() ?? [];

            if (blocking.Count > 0)
            {
                _logger.LogInformation(
                    "skip force import | unexpected rejection | {Reasons} | {Name}",
                    string.Join("; ", blocking), name
                );

                return (null, ForceImportOutcome.NotApplicable);
            }

            if (candidate.Rejections?.Any(rejection => IsSampleRejection(rejection.Reason)) is true)
            {
                _logger.LogInformation("skip file | the arr rejected it as a sample | {Name}", name);
                continue;
            }

            ManualImportFile? file = arrClient.MapCandidate(record, candidate);

            if (file is null)
            {
                _logger.LogWarning(
                    "skip force import | file belongs to other content or maps to no episode | {Name}",
                    name
                );

                return (null, ForceImportOutcome.NotApplicable);
            }

            files.Add(file);
        }

        if (files.Count is 0)
        {
            _logger.LogInformation("skip force import | no file left after skipping samples | {Title}", record.Title);
            return (null, ForceImportOutcome.NotApplicable);
        }

        return (files, null);
    }
}
