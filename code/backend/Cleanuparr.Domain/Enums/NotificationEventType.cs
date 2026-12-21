namespace Cleanuparr.Domain.Enums;

public enum NotificationEventType
{
    Test,
    FailedImportStrike,
    StalledStrike,
    SlowSpeedStrike,
    SlowTimeStrike,
    QueueItemDeleted,
    DownloadCleaned,
    CategoryChanged,
    SearchTriggered,
    SearchItemGrabbed,
    DownloadStopped,
    ForceImported,
    ErroredStrike,
    SeekerCycleCompleted,
    OrphanedFileMoved,
    OrphanedFilePurged,
    ArrUnreachable,
    DownloadClientUnreachable,
    UpdateAvailable,
    AppUpdated
}
