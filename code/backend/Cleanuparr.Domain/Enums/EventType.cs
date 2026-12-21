namespace Cleanuparr.Domain.Enums;

public enum EventType
{
    FailedImportStrike,
    StalledStrike,
    DownloadingMetadataStrike,
    SlowSpeedStrike,
    SlowTimeStrike,
    DeadTorrentStrike,
    QueueItemDeleted,
    DownloadCleaned,
    CategoryChanged,
    DownloadMarkedForDeletion,
    SearchTriggered,
    StrikeReset,
    ForceImported,
    DownloadStopped,
    ErroredStrike,
    SeekerCycleCompleted,
    OrphanedFileMoved,
    OrphanedFilePurged,
    ArrUnreachable,
    ArrRecovered,
    DownloadClientUnreachable,
    DownloadClientRecovered,

    /// <summary>
    /// Text this build does not know.
    /// </summary>
    Unknown = EnumSentinel.UnknownValue,
}
