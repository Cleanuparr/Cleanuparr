using Cleanuparr.Domain.Enums;
using Cleanuparr.StressTests.Common;
using Cleanuparr.StressTests.Generators;

namespace Cleanuparr.StressTests.Files;

public static class FileSeedLayout
{
    public static FilePlan Apply(FilePlan plan, FilesOptions options)
    {
        if (options.Layout is not FilesLayout.Orphaned)
        {
            return plan;
        }

        if (options.Client is not (DownloadClientTypeName.Transmission or DownloadClientTypeName.Amule or DownloadClientTypeName.Sabnzbd))
        {
            return plan;
        }

        Dictionary<long, TorrentData> metadata = LoadTorrentMetadata(plan, options);
        List<PlannedFile> files = new(plan.Files.Count);
        foreach (PlannedFile file in plan.Files)
        {
            if (file.IsOrphan || file.TorrentIndex is null || !metadata.TryGetValue(file.TorrentIndex.Value, out TorrentData? torrent))
            {
                files.Add(file);
                continue;
            }

            string? folder = options.Client switch
            {
                DownloadClientTypeName.Transmission or DownloadClientTypeName.Amule => torrent.Category,
                DownloadClientTypeName.Sabnzbd => torrent.IsCompleted
                    ? $"complete/{torrent.Name}"
                    : $"incomplete/{torrent.Name}",
                _ => null,
            };
            string relativePath = string.IsNullOrEmpty(folder)
                ? file.RelativePath
                : $"{folder}/{file.RelativePath}";
            files.Add(file with { RelativePath = relativePath });
        }

        return new FilePlan(files);
    }

    private static Dictionary<long, TorrentData> LoadTorrentMetadata(FilePlan plan, FilesOptions options)
    {
        long maxTorrent = plan.Files
            .Where(file => file.TorrentIndex is not null)
            .Select(file => file.TorrentIndex!.Value)
            .DefaultIfEmpty(-1)
            .Max();
        Dictionary<long, TorrentData> metadata = new();
        if (maxTorrent < 0)
        {
            return metadata;
        }

        QueueDataGenerator queue = new(options.Seed, options.TorrentCount, isSonarr: true, options.Items, options.EpisodesPerSeries);
        TorrentDataGenerator generator = new(
            options.Seed,
            (int)maxTorrent + 1,
            options.FilesPerTorrent,
            options.BlockedFileShare,
            queue);
        foreach (long index in plan.Files.Where(file => file.TorrentIndex is not null).Select(file => file.TorrentIndex!.Value).Distinct())
        {
            metadata[index] = generator.GenerateTorrent(index);
        }

        return metadata;
    }
}
