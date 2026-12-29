namespace Cleanuparr.StressTests.Common;

public sealed record PlannedFile(
    string RelativePath,
    long? TorrentIndex,
    bool IsMockFile,
    bool IsOrphan,
    bool HasHardLink);
