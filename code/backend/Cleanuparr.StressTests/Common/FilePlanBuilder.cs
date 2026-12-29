using Cleanuparr.StressTests.Generators;

namespace Cleanuparr.StressTests.Common;

public static class FilePlanBuilder
{
    public const double OrphanShare = 0.05;
    public const double HardLinkShare = 0.25;

    public static FilePlan Build(
        int seed,
        int diskEntries,
        IReadOnlyList<long> torrentIndices,
        int filesPerTorrent,
        double blockedFileShare)
    {
        if (diskEntries < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(diskEntries), "disk entries must not be negative");
        }

        if (diskEntries == 0)
        {
            return new FilePlan([]);
        }

        if (torrentIndices.Count == 0)
        {
            throw new ArgumentException("disk entries need at least one torrent to belong to", nameof(torrentIndices));
        }

        int maxTorrent = (int)torrentIndices.Max() + 1;
        QueueDataGenerator queue = new(seed, 0, isSonarr: true, 0, 1);
        TorrentDataGenerator generator = new(seed, maxTorrent, filesPerTorrent, blockedFileShare, queue);

        int orphanCount = Math.Max(1, (int)Math.Round(diskEntries * OrphanShare, MidpointRounding.AwayFromZero));
        int claimedCount = diskEntries - orphanCount;
        int mockFileCount = torrentIndices.Count * filesPerTorrent;
        if (claimedCount < mockFileCount)
        {
            throw new ArgumentException(
                $"disk entries {diskEntries} leave {claimedCount} claimed entries for {mockFileCount} torrent files");
        }

        List<PlannedFile> files = new(diskEntries);
        foreach (long torrentIndex in torrentIndices)
        {
            IReadOnlyList<TorrentFileData> torrentFiles = generator.GenerateFiles(torrentIndex);
            for (int fileIndex = 0; fileIndex < filesPerTorrent; fileIndex++)
            {
                TorrentFileData file = torrentFiles[fileIndex];
                bool hasHardLink = DeterministicRandom
                    .Create(seed, "file-hardlink", torrentIndex, fileIndex)
                    .NextBool(HardLinkShare);
                files.Add(new PlannedFile(file.Name, torrentIndex, IsMockFile: true, IsOrphan: false, hasHardLink));
            }
        }

        int extraCount = claimedCount - mockFileCount;
        for (int k = 0; k < extraCount; k++)
        {
            long torrentIndex = torrentIndices[k % torrentIndices.Count];
            string relativePath = $"torrent-{torrentIndex:D4}/extra-{k:D4}.mkv";
            bool hasHardLink = DeterministicRandom
                .Create(seed, "extra-hardlink", k)
                .NextBool(HardLinkShare);
            files.Add(new PlannedFile(relativePath, torrentIndex, IsMockFile: false, IsOrphan: false, hasHardLink));
        }

        for (int k = 0; k < orphanCount; k++)
        {
            files.Add(new PlannedFile($"orphan-{k:D5}.mkv", null, IsMockFile: false, IsOrphan: true, HasHardLink: false));
        }

        return new FilePlan(files);
    }
}
