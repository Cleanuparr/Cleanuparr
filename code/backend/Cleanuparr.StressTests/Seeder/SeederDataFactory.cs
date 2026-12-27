using Cleanuparr.Domain.Enums;
using Cleanuparr.Persistence.Models.Events;
using Cleanuparr.Persistence.Models.State;
using Cleanuparr.StressTests.Common;

namespace Cleanuparr.StressTests.Seeder;

/// <summary>
/// Builds every seeded row from its table name and index, so rows are reproducible
/// and any foreign key can be derived without holding earlier rows in memory.
/// </summary>
public sealed class SeederDataFactory
{
    private const int RetentionDays = 30;

    private static readonly JobType[] JobTypes =
    [
        JobType.QueueCleaner,
        JobType.MalwareBlocker,
        JobType.DownloadCleaner,
        JobType.BlacklistSynchronizer,
        JobType.Seeker,
        JobType.CustomFormatScoreSyncer,
    ];

    private static readonly StrikeType[] StrikeTypes =
    [
        StrikeType.Stalled,
        StrikeType.DownloadingMetadata,
        StrikeType.FailedImport,
        StrikeType.SlowSpeed,
        StrikeType.SlowTime,
        StrikeType.DeadTorrent,
        StrikeType.Errored,
    ];

    private static readonly DeleteReason[] DeleteReasons =
    [
        DeleteReason.Stalled,
        DeleteReason.FailedImport,
        DeleteReason.DownloadingMetadata,
        DeleteReason.SlowSpeed,
        DeleteReason.SlowTime,
        DeleteReason.AllFilesSkipped,
        DeleteReason.AllFilesSkippedByQBit,
        DeleteReason.AllFilesBlocked,
        DeleteReason.AtLeastOneFileBlocked,
        DeleteReason.DownloadFailed,
        DeleteReason.Errored,
    ];

    private static readonly SeekerSearchReason[] SearchReasons =
    [
        SeekerSearchReason.Missing,
        SeekerSearchReason.QualityCutoffNotMet,
        SeekerSearchReason.CustomFormatScoreBelowCutoff,
        SeekerSearchReason.Replacement,
    ];

    private static readonly SeekerContentKind[] ContentKinds =
    [
        SeekerContentKind.Standard,
        SeekerContentKind.Daily,
        SeekerContentKind.Anime,
        SeekerContentKind.Special,
    ];

    private static readonly string[] Categories =
    [
        "sonarr",
        "sonarr-4k",
        "radarr",
        "radarr-4k",
        "tv",
        "movies",
        "anime",
        "cleanuparr-unlinked",
    ];

    private static readonly string[] QualityProfiles =
    [
        "Any",
        "HD-1080p",
        "UHD-2160p",
        "Remux-1080p",
        "WEB-1080p",
    ];

    private static readonly string[] ImportFailureReasons =
    [
        "No files found are eligible for import",
        "Not a preferred word upgrade for existing episode file(s)",
        "Unable to parse file",
        "Release rejected by custom format score",
        "Sample file detected",
        "Episode file already imported at higher quality",
        "Archive file is corrupt",
    ];

    private static readonly string[] OrphanedExtensions =
    [
        ".mkv",
        ".mp4",
        ".avi",
        ".srt",
        ".m4v",
    ];

    private static readonly string[] Adjectives =
    [
        "Silent", "Hidden", "Golden", "Broken", "Crimson", "Frozen", "Distant", "Eternal",
        "Lost", "Burning", "Quiet", "Wild", "Last", "Secret", "Endless", "Forgotten",
    ];

    private static readonly string[] Nouns =
    [
        "Harbor", "Kingdom", "Signal", "Garden", "River", "Shadow", "Empire", "Valley",
        "Horizon", "Mirror", "Forest", "Station", "Island", "City", "Road", "Star",
        "Bridge", "Tower", "Ocean", "Desert",
    ];

    private static readonly string[] ReleaseGroups =
    [
        "NTb", "FLUX", "SPARKS", "STRESS", "Scene", "KILLERS", "Framestor", "MeGusta",
    ];

    private readonly int _seed;
    private readonly DateTimeOffset _now;
    private readonly SeederSizes _sizes;

    public SeederDataFactory(SeederOptions options)
    {
        _seed = options.Seed;
        _now = options.Now;
        _sizes = options.Sizes;
    }

    public SeederSizes Sizes => _sizes;

    public JobRun BuildJobRun(long index)
    {
        DeterministicRandom random = DeterministicRandom.Create(_seed, "job-runs", index);
        JobType type = JobTypes[random.NextInt(JobTypes.Length)];
        DateTimeOffset startedAt = RandomTimestamp(ref random, RetentionDays, guardMinutes: 10);
        int durationSeconds = random.NextInt(1, 300);
        bool failed = random.NextBool(0.04);
        return new JobRun
        {
            Id = Id("job-runs", index),
            Type = type,
            StartedAt = startedAt,
            CompletedAt = Clamp(startedAt.AddSeconds(durationSeconds)),
            Status = failed ? JobRunStatus.Failed : JobRunStatus.Completed,
            ErrorMessage = failed ? Pick(ref random, "Connection refused", "Request timed out", "Unexpected response from arr", "Database is locked") : null,
        };
    }

    public DownloadItem BuildDownloadItem(long index)
    {
        DeterministicRandom random = DeterministicRandom.Create(_seed, "download-items", index);
        long seriesId = 1 + index % 2000;
        int season = random.NextInt(1, 6);
        int episode = 1 + random.NextInt(1, 25);
        bool sonarrStyle = index % 2 == 0;
        string title = sonarrStyle
            ? $"{SeriesTitle(seriesId)} S{season:D2}E{episode:D2} {ReleaseSuffix(ref random)}"
            : $"{MovieTitle(1 + index % 1500)} ({2018 + random.NextInt(0, 8)}) {ReleaseSuffix(ref random)}";
        bool removed = index % 7 == 0;
        bool marked = removed || index % 11 == 0;
        return new DownloadItem
        {
            Id = Id("download-items", index),
            DownloadId = random.NextHex(20),
            Title = title,
            IsMarkedForRemoval = marked,
            IsRemoved = removed,
            IsReturning = removed && index % 3 == 0,
        };
    }

    public Strike BuildStrike(long index)
    {
        DeterministicRandom random = DeterministicRandom.Create(_seed, "strikes", index);
        StrikeType type = StrikeTypes[random.NextInt(StrikeTypes.Length)];
        long downloadItemIndex = Mod(index, _sizes.DownloadItems);
        long jobRunIndex = Mod(index * 7 + 3, _sizes.JobRuns);
        return new Strike
        {
            Id = Id("strikes", index),
            DownloadItemId = Id("download-items", downloadItemIndex),
            JobRunId = Id("job-runs", jobRunIndex),
            Type = type,
            CreatedAt = RandomTimestamp(ref random),
            LastDownloadedBytes = type is StrikeType.Stalled or StrikeType.DownloadingMetadata
                ? random.NextInt(0, 500_000) * 1024L
                : null,
            IsDryRun = random.NextBool(0.04),
        };
    }

    public AppEvent BuildAppEvent(long index)
    {
        DeterministicRandom random = DeterministicRandom.Create(_seed, "events", index);
        int bucket = random.NextInt(100);
        DateTimeOffset timestamp = RandomTimestamp(ref random);
        int slot = random.NextInt(4);
        Guid arrInstanceId = Id("arr-instance", slot);
        int clientSlot = random.NextInt(4);
        Guid downloadClientId = Id("download-client", clientSlot);
        long itemIndex = Mod(index, _sizes.DownloadItems);
        string itemTitle = ItemTitle(itemIndex, index);
        string itemHash = ItemHash(itemIndex, index);
        Guid? jobRunId = _sizes.JobRuns > 0 ? Id("job-runs", Mod(index * 5 + 1, _sizes.JobRuns)) : null;

        AppEvent appEvent = new()
        {
            Id = Id("events", index),
            Timestamp = timestamp,
            Severity = EventSeverity.Information,
            IsDryRun = random.NextBool(0.05),
            TrackingId = random.NextBool(0.15) ? random.NextGuid() : null,
        };

        if (bucket < 25 && _sizes.Strikes > 0)
        {
            long strikeIndex = Mod(index, _sizes.Strikes);
            Strike strike = BuildStrike(strikeIndex);
            EventType eventType = MapStrikeEventType(strike.Type);
            int strikeCount = 1 + (int)(index % 5);
            appEvent.EventType = eventType;
            appEvent.Severity = EventSeverity.Important;
            appEvent.Message = $"Item '{itemTitle}' has been struck {strikeCount} times for reason '{strike.Type}'";
            appEvent.StrikeId = strike.Id;
            appEvent.JobRunId = strike.JobRunId;
            appEvent.ArrInstanceId = eventType == EventType.DeadTorrentStrike ? null : arrInstanceId;
            appEvent.DownloadClientId = downloadClientId;
            appEvent.ItemTitle = itemTitle;
            appEvent.ItemHash = itemHash;
            appEvent.StrikeCount = strikeCount;
            appEvent.FailedImportReasons = eventType == EventType.FailedImportStrike
                ? [Pick(ref random, ImportFailureReasons), Pick(ref random, ImportFailureReasons)]
                : [];
            return appEvent;
        }

        if (bucket < 45)
        {
            appEvent.EventType = EventType.SearchTriggered;
            appEvent.Message = $"Search triggered for {itemTitle}";
            appEvent.JobRunId = jobRunId;
            appEvent.ArrInstanceId = arrInstanceId;
            appEvent.ItemTitle = itemTitle;
            appEvent.SearchType = random.NextBool(0.25) ? SeekerSearchType.Replacement : SeekerSearchType.Proactive;
            appEvent.SearchReason = SearchReasons[random.NextInt(SearchReasons.Length)];
            appEvent.ContentKind = ContentKinds[random.NextInt(ContentKinds.Length)];
            appEvent.SearchStatus = PickSearchStatus(ref random);
            appEvent.CycleId = _sizes.SeekerCycles > 0 ? Id("seeker-cycles", Mod(index, _sizes.SeekerCycles)) : null;
            appEvent.CompletedAt = appEvent.SearchStatus is SearchCommandStatus.Completed or SearchCommandStatus.Failed
                ? Clamp(timestamp.AddMinutes(random.NextInt(1, 31)))
                : null;
            appEvent.GrabbedItems = appEvent.SearchStatus is SearchCommandStatus.Completed && random.NextBool(0.45)
                ? [$"{itemTitle} {ReleaseSuffix(ref random)}"]
                : [];
            return appEvent;
        }

        if (bucket < 58)
        {
            DeleteReason reason = DeleteReasons[random.NextInt(DeleteReasons.Length)];
            bool removeFromClient = random.NextBool(0.8);
            appEvent.EventType = EventType.QueueItemDeleted;
            appEvent.Severity = EventSeverity.Important;
            appEvent.Message = $"Deleting item from queue with reason: {reason}";
            appEvent.JobRunId = jobRunId;
            appEvent.ArrInstanceId = arrInstanceId;
            appEvent.DownloadClientId = downloadClientId;
            appEvent.ItemTitle = itemTitle;
            appEvent.ItemHash = itemHash;
            appEvent.DeleteReason = reason;
            appEvent.RemoveFromClient = removeFromClient;
            return appEvent;
        }

        if (bucket < 67)
        {
            CleanReason reason = random.NextBool(0.5) ? CleanReason.MaxRatioReached : CleanReason.MaxSeedTimeReached;
            appEvent.EventType = EventType.DownloadCleaned;
            appEvent.Severity = EventSeverity.Important;
            appEvent.Message = $"Cleaned item from download client with reason: {reason}";
            appEvent.JobRunId = jobRunId;
            appEvent.DownloadClientId = downloadClientId;
            appEvent.ItemTitle = itemTitle;
            appEvent.ItemHash = itemHash;
            appEvent.CleanReason = reason;
            appEvent.CleanedCategory = Categories[random.NextInt(Categories.Length)];
            appEvent.SeedRatio = Math.Round(random.NextDouble() * 4 + 0.5, 2);
            appEvent.SeedingTimeHours = Math.Round(random.NextDouble() * 300 + 24, 1);
            return appEvent;
        }

        if (bucket < 71)
        {
            CleanReason reason = random.NextBool(0.5) ? CleanReason.MaxRatioReached : CleanReason.MaxSeedTimeReached;
            appEvent.EventType = EventType.DownloadStopped;
            appEvent.Severity = EventSeverity.Important;
            appEvent.Message = $"Stopped item in download client with reason: {reason}";
            appEvent.JobRunId = jobRunId;
            appEvent.DownloadClientId = downloadClientId;
            appEvent.ItemTitle = itemTitle;
            appEvent.ItemHash = itemHash;
            appEvent.CleanReason = reason;
            appEvent.CleanedCategory = Categories[random.NextInt(Categories.Length)];
            appEvent.SeedRatio = Math.Round(random.NextDouble() * 4 + 0.5, 2);
            appEvent.SeedingTimeHours = Math.Round(random.NextDouble() * 300 + 24, 1);
            return appEvent;
        }

        if (bucket < 75)
        {
            string oldCategory = Categories[random.NextInt(Categories.Length)];
            bool isTag = random.NextBool(0.5);
            string newCategory = isTag ? "cleanuparr-unlinked" : Categories[random.NextInt(Categories.Length)];
            appEvent.EventType = EventType.CategoryChanged;
            appEvent.Message = isTag
                ? $"Tag '{newCategory}' added to download"
                : $"Category changed from '{oldCategory}' to '{newCategory}'";
            appEvent.JobRunId = jobRunId;
            appEvent.DownloadClientId = downloadClientId;
            appEvent.ItemTitle = itemTitle;
            appEvent.ItemHash = itemHash;
            appEvent.OldCategory = oldCategory;
            appEvent.NewCategory = newCategory;
            appEvent.IsCategoryTag = isTag;
            return appEvent;
        }

        if (bucket < 78)
        {
            appEvent.EventType = EventType.DownloadMarkedForDeletion;
            appEvent.Severity = EventSeverity.Important;
            appEvent.Message = "Download marked for deletion";
            appEvent.JobRunId = jobRunId;
            appEvent.ArrInstanceId = arrInstanceId;
            appEvent.DownloadClientId = downloadClientId;
            appEvent.ItemTitle = itemTitle;
            appEvent.ItemHash = itemHash;
            return appEvent;
        }

        if (bucket < 81)
        {
            appEvent.EventType = EventType.ForceImported;
            appEvent.Severity = EventSeverity.Important;
            appEvent.Message = "Imported a download the arr had blocked";
            appEvent.JobRunId = jobRunId;
            appEvent.ArrInstanceId = arrInstanceId;
            appEvent.DownloadClientId = downloadClientId;
            appEvent.ItemTitle = itemTitle;
            appEvent.ItemHash = itemHash;
            return appEvent;
        }

        if (bucket < 85)
        {
            StrikeType strikeType = StrikeTypes[random.NextInt(StrikeTypes.Length)];
            int strikeCount = 1 + random.NextInt(4);
            appEvent.EventType = EventType.StrikeReset;
            appEvent.Message = $"'{itemTitle}' recovered, {strikeCount} '{strikeType}' strike(s) reset";
            appEvent.JobRunId = jobRunId;
            appEvent.ArrInstanceId = arrInstanceId;
            appEvent.DownloadClientId = downloadClientId;
            appEvent.ItemTitle = itemTitle;
            appEvent.ItemHash = itemHash;
            appEvent.StrikeCount = strikeCount;
            return appEvent;
        }

        if (bucket < 89)
        {
            bool purged = random.NextBool(0.5);
            string extension = OrphanedExtensions[random.NextInt(OrphanedExtensions.Length)];
            string sourcePath = $"/downloads/complete/{Slug(SeriesTitle(1 + index % 2000))}/{Slug(itemTitle)}{extension}";
            string destinationPath = $"/config/orphaned/{index % 2000}/{Slug(itemTitle)}-{index % 100000}{extension}";
            appEvent.EventType = purged ? EventType.OrphanedFilePurged : EventType.OrphanedFileMoved;
            appEvent.Severity = EventSeverity.Important;
            appEvent.Message = purged
                ? $"Purged orphaned file {sourcePath}"
                : $"Moved orphaned file from {sourcePath} to {destinationPath}";
            appEvent.DownloadClientId = downloadClientId;
            appEvent.OrphanedSourcePath = sourcePath;
            appEvent.OrphanedDestinationPath = purged ? null : destinationPath;
            return appEvent;
        }

        if (bucket < 93)
        {
            Guid? cycleId = _sizes.SeekerCycles > 0 ? Id("seeker-cycles", Mod(index, _sizes.SeekerCycles)) : null;
            int searches = 1 + random.NextInt(50);
            appEvent.EventType = EventType.SeekerCycleCompleted;
            appEvent.Message = $"Seeker cycle completed with {searches} searches";
            appEvent.JobRunId = jobRunId;
            appEvent.ArrInstanceId = arrInstanceId;
            appEvent.CycleId = cycleId;
            return appEvent;
        }

        if (bucket < 97)
        {
            bool unreachable = random.NextBool(0.5);
            appEvent.EventType = unreachable ? EventType.ArrUnreachable : EventType.ArrRecovered;
            appEvent.Severity = unreachable ? EventSeverity.Warning : EventSeverity.Information;
            appEvent.Message = unreachable
                ? $"Arr instance {ArrName(slot)} is unreachable"
                : $"Arr instance {ArrName(slot)} recovered";
            appEvent.ArrInstanceId = arrInstanceId;
            return appEvent;
        }

        {
            bool unreachable = random.NextBool(0.5);
            appEvent.EventType = unreachable ? EventType.DownloadClientUnreachable : EventType.DownloadClientRecovered;
            appEvent.Severity = unreachable ? EventSeverity.Warning : EventSeverity.Information;
            appEvent.Message = unreachable
                ? $"Download client {ClientName(clientSlot)} is unreachable"
                : $"Download client {ClientName(clientSlot)} recovered";
            appEvent.DownloadClientId = downloadClientId;
            return appEvent;
        }
    }

    public ManualEvent BuildManualEvent(long index)
    {
        DeterministicRandom random = DeterministicRandom.Create(_seed, "manual-events", index);
        bool recurring = index % 2 == 0;
        long unresolvedCount = Math.Min(_sizes.ManualEvents, 8);
        bool unresolved = index < unresolvedCount;
        long itemIndex = Mod(index, _sizes.DownloadItems);
        string itemTitle = ItemTitle(itemIndex, index);
        string itemHash = unresolved ? random.NextHex(20) : ItemHash(itemIndex, index);
        DateTimeOffset timestamp = unresolved ? RandomTimestamp(ref random, 7) : RandomTimestamp(ref random, RetentionDays - 2);
        int slot = random.NextInt(4);
        DateTimeOffset? resolvedAt = unresolved
            ? null
            : Clamp(timestamp.AddHours(random.NextInt(1, 49)));
        int downloadClientSlot = random.NextInt(4);
        return new ManualEvent
        {
            Id = Id("manual-events", index),
            Timestamp = timestamp,
            Message = recurring
                ? "Download keeps coming back after deletion\nTo prevent further issues, please consult the prerequisites: https://cleanuparr.github.io/Cleanuparr/docs/installation/"
                : "Replacement search was not triggered after removal\nPlease trigger a manual search if needed",
            Severity = recurring ? EventSeverity.Important : EventSeverity.Warning,
            Type = recurring ? ManualEventType.RecurringDownload : ManualEventType.SearchNotTriggered,
            ItemTitle = itemTitle,
            ItemHash = itemHash,
            StrikeCount = recurring ? random.NextInt(2, 6) : null,
            IsResolved = !unresolved,
            ResolvedAt = resolvedAt,
            JobRunId = _sizes.JobRuns > 0 ? Id("job-runs", Mod(index * 3 + 2, _sizes.JobRuns)) : null,
            InstanceType = ArrType(slot),
            InstanceUrl = ArrUrl(slot),
            DownloadClientType = ClientType(downloadClientSlot),
            DownloadClientName = ClientName(downloadClientSlot),
            IsDryRun = random.NextBool(0.04),
        };
    }

    public SeekerCycle BuildSeekerCycle(long index)
    {
        DeterministicRandom random = DeterministicRandom.Create(_seed, "seeker-cycles", index);
        int slot = random.NextInt(4);
        bool isOpen = index % 20 == 0;
        DateTimeOffset startedAt = isOpen
            ? Clamp(_now.AddMinutes(-random.NextInt(1, 600)))
            : RandomTimestamp(ref random, RetentionDays, guardMinutes: 180);
        DateTimeOffset? completedAt = isOpen ? null : Clamp(startedAt.AddMinutes(random.NextInt(1, 180)));
        int libraryItems = random.NextInt(100, 5000);
        int releasedItems = (int)(libraryItems * (0.75 + random.NextDouble() * 0.25));
        int monitoredItems = (int)(releasedItems * (0.8 + random.NextDouble() * 0.2));
        int tagFilteredItems = (int)(monitoredItems * (0.85 + random.NextDouble() * 0.15));
        int eligibleNow = tagFilteredItems;
        int eligibleAtStart = Math.Max(1, eligibleNow + random.NextInt(-200, 201));
        int searchedUnits = isOpen ? random.NextInt(0, Math.Max(1, eligibleNow / 2 + 1)) : eligibleAtStart;
        searchedUnits = Math.Min(searchedUnits, eligibleNow);
        int grabbedUnits = (int)(searchedUnits * random.NextDouble() * 0.4);
        int remainingUnits = isOpen ? Math.Max(0, eligibleNow - searchedUnits) : 0;
        int queuedUnits = random.NextInt(0, Math.Max(1, eligibleNow / 10 + 1));
        int recentlyGrabbedUnits = random.NextInt(0, Math.Max(1, eligibleNow / 12 + 1));
        int restingUnits = random.NextInt(0, Math.Max(1, eligibleNow / 15 + 1));
        return new SeekerCycle
        {
            Id = Id("seeker-cycles", index),
            ArrInstanceId = Id("arr-instance", slot),
            StartedAt = startedAt,
            CompletedAt = completedAt,
            CompletionReason = isOpen ? null : Pick(ref random, SeekerCycleCompletionReason.Completed, SeekerCycleCompletionReason.Reset),
            NotifiedAt = completedAt is null ? null : Clamp(completedAt.Value.AddSeconds(random.NextInt(1, 30))),
            EligibleAtStart = eligibleAtStart,
            EligibleNow = eligibleNow,
            RemainingUnits = remainingUnits,
            SearchedUnits = searchedUnits,
            GrabbedUnits = grabbedUnits,
            LibraryItems = libraryItems,
            ReleasedItems = releasedItems,
            MonitoredItems = monitoredItems,
            TagFilteredItems = tagFilteredItems,
            QueuedUnits = queuedUnits,
            RecentlyGrabbedUnits = recentlyGrabbedUnits,
            RestingUnits = restingUnits,
            FunnelCountedAt = completedAt ?? Clamp(startedAt.AddMinutes(random.NextInt(1, 120))),
            IsDryRun = random.NextBool(0.04),
        };
    }

    public SeekerHistory BuildSeekerHistory(long index)
    {
        DeterministicRandom random = DeterministicRandom.Create(_seed, "seeker-history", index);
        int slot = random.NextInt(4);
        InstanceType itemType = ArrType(slot);
        long externalItemId;
        long episodeId;
        int seasonNumber;
        string title;
        if (itemType is InstanceType.Radarr)
        {
            externalItemId = 1 + index;
            episodeId = 0;
            seasonNumber = 0;
            title = MovieTitle(externalItemId);
        }
        else
        {
            long seriesId = 1 + index / 20;
            int episode = (int)(index % 20) + 1;
            seasonNumber = 1 + (int)(index % 5);
            externalItemId = seriesId;
            episodeId = seriesId * 10000 + episode;
            title = $"{SeriesTitle(seriesId)} S{seasonNumber:D2}E{episode:D2}";
        }

        DateTimeOffset lastSearchedAt = TimestampForCycle(ref random, index);
        int searchCount = random.NextInt(1, 7);
        int grabs = random.NextInt(0, searchCount + 1);
        int consecutiveMisses = grabs == searchCount ? 0 : random.NextInt(0, 5);
        return new SeekerHistory
        {
            Id = Id("seeker-history", index),
            ArrInstanceId = Id("arr-instance", slot),
            ExternalItemId = externalItemId,
            ItemType = itemType,
            SeasonNumber = seasonNumber,
            EpisodeId = episodeId,
            ContentKind = ContentKinds[random.NextInt(ContentKinds.Length)],
            CycleId = _sizes.SeekerCycles > 0
                ? Id("seeker-cycles", Mod(index, _sizes.SeekerCycles))
                : Id("seeker-cycles", index),
            LastSearchedAt = lastSearchedAt,
            ItemTitle = title,
            SearchCount = searchCount,
            Grabs = grabs,
            ConsecutiveMisses = consecutiveMisses,
            LastMissAt = consecutiveMisses > 0 ? Clamp(lastSearchedAt.AddMinutes(-random.NextInt(1, 240))) : null,
            LastOutcome = PickOutcome(ref random, consecutiveMisses),
            IsDryRun = random.NextBool(0.05),
        };
    }

    public CustomFormatScoreEntry BuildCustomFormatScoreEntry(long index)
    {
        DeterministicRandom random = DeterministicRandom.Create(_seed, "cf-entries", index);
        int slot = random.NextInt(4);
        InstanceType itemType = ArrType(slot);
        long externalItemId;
        long episodeId;
        int? seasonNumber;
        DateTimeOffset? airDateUtc;
        DateTimeOffset? lastSearchTime;
        string title;
        if (itemType is InstanceType.Radarr)
        {
            externalItemId = 1 + index;
            episodeId = 0;
            seasonNumber = null;
            airDateUtc = null;
            lastSearchTime = null;
            title = MovieTitle(externalItemId);
        }
        else
        {
            long seriesId = 1 + index / 20;
            int episode = (int)(index % 20) + 1;
            seasonNumber = 1 + (int)(index % 5);
            externalItemId = seriesId;
            episodeId = seriesId * 10000 + episode;
            airDateUtc = GeneratorTimelineDate(ref random);
            lastSearchTime = random.NextBool(0.3) ? RandomTimestamp(ref random, RetentionDays) : null;
            title = $"{SeriesTitle(seriesId)} S{seasonNumber:D2}E{episode:D2}";
        }

        int[] cutoffs = [0, 100, 200];
        int cutoff = cutoffs[random.NextInt(cutoffs.Length)];
        int currentScore = random.NextInt(-50, 401);
        return new CustomFormatScoreEntry
        {
            Id = Id("cf-entries", index),
            ArrInstanceId = Id("arr-instance", slot),
            ExternalItemId = externalItemId,
            EpisodeId = episodeId,
            ItemType = itemType,
            Title = title,
            FileId = 500_000 + index,
            CurrentScore = currentScore,
            CutoffScore = cutoff,
            QualityProfileName = QualityProfiles[random.NextInt(QualityProfiles.Length)],
            IsMonitored = random.NextBool(0.9),
            LastSyncedAt = RandomTimestamp(ref random),
            LastUpgradedAt = currentScore > cutoff && random.NextBool(0.4) ? RandomTimestamp(ref random) : null,
            SeasonNumber = seasonNumber,
            AirDateUtc = airDateUtc,
            LastSearchTime = lastSearchTime,
        };
    }

    public CustomFormatScoreHistory BuildCustomFormatScoreHistory(long index)
    {
        DeterministicRandom random = DeterministicRandom.Create(_seed, "cf-history", index);
        long entryIndex = Mod(index, _sizes.CustomFormatScoreEntries);
        CustomFormatScoreEntry entry = BuildCustomFormatScoreEntry(entryIndex);
        DateTimeOffset recordedAt = Clamp(entry.LastSyncedAt.AddMinutes(-random.NextInt(1, 24 * 60)));
        bool isUpgrade = index >= _sizes.CustomFormatScoreEntries;
        int score = isUpgrade ? Math.Min(entry.CurrentScore, entry.CutoffScore + random.NextInt(-40, 41)) : entry.CurrentScore;
        return new CustomFormatScoreHistory
        {
            Id = Id("cf-history", index),
            ArrInstanceId = entry.ArrInstanceId,
            ExternalItemId = entry.ExternalItemId,
            EpisodeId = entry.EpisodeId,
            ItemType = entry.ItemType,
            Title = entry.Title,
            Score = score,
            CutoffScore = entry.CutoffScore,
            RecordedAt = recordedAt,
        };
    }

    private DateTimeOffset TimestampForCycle(ref DeterministicRandom random, long index)
    {
        if (_sizes.SeekerCycles == 0)
        {
            return RandomTimestamp(ref random);
        }

        SeekerCycle cycle = BuildSeekerCycle(Mod(index, _sizes.SeekerCycles));
        DateTimeOffset upper = cycle.CompletedAt ?? _now;
        long spanTicks = Math.Max(0, upper.UtcTicks - cycle.StartedAt.UtcTicks);
        long offset = (long)(random.NextDouble() * spanTicks);
        offset -= offset % 10;
        return new DateTimeOffset(cycle.StartedAt.UtcTicks + offset, TimeSpan.Zero);
    }

    private DateTimeOffset RandomTimestamp(ref DeterministicRandom random, int maxDaysBack = RetentionDays, int guardMinutes = 0)
    {
        long maxTicks = ((long)maxDaysBack * 86400 - guardMinutes * 60) * TimeSpan.TicksPerSecond;
        long offset = (long)(random.NextDouble() * Math.Max(1, maxTicks));
        offset -= offset % 10;
        if (offset < 0)
        {
            offset = 0;
        }

        return new DateTimeOffset(_now.UtcTicks - offset, TimeSpan.Zero);
    }

    private DateTimeOffset Clamp(DateTimeOffset value)
    {
        if (value > _now)
        {
            return _now;
        }

        long ticks = value.UtcTicks;
        return new DateTimeOffset(ticks - (ticks % 10), TimeSpan.Zero);
    }

    private static DateTimeOffset GeneratorTimelineDate(ref DeterministicRandom random)
    {
        DateTimeOffset origin = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset date = origin.AddDays(random.NextInt(0, 5 * 365));
        return new DateTimeOffset(date.UtcTicks - (date.UtcTicks % 10), TimeSpan.Zero);
    }

    private Guid Id(string table, long index)
    {
        DeterministicRandom random = DeterministicRandom.Create(_seed, $"id:{table}", index);
        return random.NextGuid();
    }

    private static long Mod(long value, long count)
    {
        if (count <= 0)
        {
            return 0;
        }

        long result = value % count;
        return result < 0 ? result + count : result;
    }

    private string ItemTitle(long itemIndex, long fallbackIndex)
    {
        if (_sizes.DownloadItems > 0)
        {
            DeterministicRandom random = DeterministicRandom.Create(_seed, "item-title", itemIndex);
            bool sonarrStyle = itemIndex % 2 == 0;
            return sonarrStyle
                ? $"{SeriesTitle(1 + itemIndex % 2000)} S{random.NextInt(1, 6):D2}E{random.NextInt(1, 25):D2} {ReleaseSuffix(ref random)}"
                : $"{MovieTitle(1 + itemIndex % 1500)} ({2018 + random.NextInt(0, 8)}) {ReleaseSuffix(ref random)}";
        }

        return $"{AdjectiveWord(fallbackIndex)} {NounWord(fallbackIndex)}";
    }

    private string ItemHash(long itemIndex, long fallbackIndex)
    {
        if (_sizes.DownloadItems > 0)
        {
            return BuildDownloadItem(itemIndex).DownloadId;
        }

        return DeterministicRandom.Create(_seed, "fallback-hash", fallbackIndex).NextHex(20);
    }

    private static string SeriesTitle(long seriesId)
    {
        return $"{AdjectiveWord(seriesId)} {NounWord(seriesId * 3)} {seriesId}";
    }

    private static string MovieTitle(long movieId)
    {
        return $"{AdjectiveWord(movieId * 5)} {NounWord(movieId * 7)}";
    }

    private static string AdjectiveWord(long index)
    {
        return Adjectives[(int)(Mod(index, Adjectives.Length))];
    }

    private static string NounWord(long index)
    {
        return Nouns[(int)(Mod(index, Nouns.Length))];
    }

    private string ReleaseSuffix(ref DeterministicRandom random)
    {
        string[] resolutions = ["720p", "1080p", "2160p"];
        string[] sources = ["WEB-DL", "BluRay", "HDTV", "WEBRip"];
        string[] codecs = ["x264", "x265", "H.264", "H.265"];
        return $"{resolutions[random.NextInt(resolutions.Length)]} {sources[random.NextInt(sources.Length)]} DDP5.1 {codecs[random.NextInt(codecs.Length)]}-{ReleaseGroups[random.NextInt(ReleaseGroups.Length)]}";
    }

    private static string Slug(string value)
    {
        char[] chars = new char[value.Length];
        int length = 0;
        foreach (char c in value)
        {
            char lower = char.ToLowerInvariant(c);
            if (char.IsLetterOrDigit(lower))
            {
                chars[length++] = lower;
            }
            else if (length == 0 || chars[length - 1] != '.')
            {
                chars[length++] = '.';
            }
        }

        return new string(chars, 0, length).Trim('.');
    }

    private static string Pick(ref DeterministicRandom random, params string[] values)
    {
        return values[random.NextInt(values.Length)];
    }

    private static TEnum Pick<TEnum>(ref DeterministicRandom random, params TEnum[] values) where TEnum : struct, Enum
    {
        return values[random.NextInt(values.Length)];
    }

    private static EventType MapStrikeEventType(StrikeType type) => type switch
    {
        StrikeType.Stalled => EventType.StalledStrike,
        StrikeType.DownloadingMetadata => EventType.DownloadingMetadataStrike,
        StrikeType.FailedImport => EventType.FailedImportStrike,
        StrikeType.SlowSpeed => EventType.SlowSpeedStrike,
        StrikeType.SlowTime => EventType.SlowTimeStrike,
        StrikeType.DeadTorrent => EventType.DeadTorrentStrike,
        _ => EventType.ErroredStrike,
    };

    private static SearchCommandStatus PickSearchStatus(ref DeterministicRandom random)
    {
        int value = random.NextInt(100);
        if (value < 65)
        {
            return SearchCommandStatus.Completed;
        }

        if (value < 80)
        {
            return SearchCommandStatus.Pending;
        }

        if (value < 90)
        {
            return SearchCommandStatus.Started;
        }

        if (value < 96)
        {
            return SearchCommandStatus.Failed;
        }

        return SearchCommandStatus.TimedOut;
    }

    private static SeekerSearchOutcome? PickOutcome(ref DeterministicRandom random, int consecutiveMisses)
    {
        if (consecutiveMisses > 0)
        {
            return SeekerSearchOutcome.NothingGrabbed;
        }

        return random.NextInt(10) switch
        {
            < 4 => SeekerSearchOutcome.Grabbed,
            < 8 => SeekerSearchOutcome.NothingGrabbed,
            8 => SeekerSearchOutcome.Failed,
            _ => null,
        };
    }

    private static InstanceType ArrType(int slot) => slot % 2 == 0 ? InstanceType.Sonarr : InstanceType.Radarr;

    private static string ArrUrl(int slot) => slot switch
    {
        0 => "http://sonarr:8989",
        1 => "http://radarr:7878",
        2 => "http://sonarr-4k:8989",
        _ => "http://radarr-4k:7878",
    };

    private static string ArrName(int slot) => slot switch
    {
        0 => "Sonarr",
        1 => "Radarr",
        2 => "Sonarr 4K",
        _ => "Radarr 4K",
    };

    private static DownloadClientTypeName ClientType(int slot) => slot switch
    {
        0 => DownloadClientTypeName.qBittorrent,
        1 => DownloadClientTypeName.Transmission,
        2 => DownloadClientTypeName.Deluge,
        _ => DownloadClientTypeName.rTorrent,
    };

    private static string ClientName(int slot) => slot switch
    {
        0 => "qBittorrent",
        1 => "Transmission",
        2 => "Deluge",
        _ => "rTorrent",
    };
}
