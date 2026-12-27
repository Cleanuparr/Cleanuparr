namespace Cleanuparr.StressTests.Generators;

public sealed record TorrentData(
    long Index,
    string Hash,
    string Name,
    TorrentLoadProfile Profile,
    double Progress,
    long TotalSize,
    long Downloaded,
    int DownloadSpeed,
    double Ratio,
    long EtaSeconds,
    long SeedingTimeSeconds,
    DateTimeOffset AddedOn,
    DateTimeOffset? CompletedOn,
    DateTimeOffset LastActivity,
    string Category,
    IReadOnlyList<string> Tags,
    string TrackerUrl,
    string TrackerDomain,
    bool IsPrivate,
    string SavePath)
{
    public bool IsCompleted => Profile is TorrentLoadProfile.Seeding or TorrentLoadProfile.StalledSeeding;
}
