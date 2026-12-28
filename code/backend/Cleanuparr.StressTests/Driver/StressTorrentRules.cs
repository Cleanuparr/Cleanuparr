using Cleanuparr.Domain.Enums;
using Cleanuparr.StressTests.Generators;

namespace Cleanuparr.StressTests.Driver;

public static class StressTorrentRules
{
    public const int QueueMaxStrikes = 3;
    public const string SlowMinSpeed = "1 MB";
    public const string StallRuleName = "stress-stall";
    public const string SlowRuleName = "stress-slow";

    public static readonly IReadOnlyList<string> Categories =
    [
        "stress-cat-0",
        "stress-cat-1",
        "stress-cat-2",
    ];

    public static readonly IReadOnlyList<string> Trackers =
    [
        "tracker-0.stress.test",
        "tracker-1.stress.test",
    ];

    public static readonly IReadOnlyList<string> Tags =
    [
        "stress-tag-0",
        "stress-tag-1",
    ];

    public static readonly IReadOnlyList<SeedingRuleDescription> SeedingRules =
    [
        new SeedingRuleDescription(
            "stress-ratio",
            ["stress-cat-0", "stress-cat-1"],
            ["tracker-0.stress.test"],
            ["stress-tag-0"],
            [],
            1,
            2.0,
            0,
            -1),
        new SeedingRuleDescription(
            "stress-time",
            ["stress-cat-1", "stress-cat-2"],
            ["tracker-1.stress.test"],
            [],
            ["stress-tag-1"],
            2,
            -1,
            0,
            12),
    ];

    public static TorrentDataGenerator CreateGenerator(DriverOptions options)
    {
        QueueDataGenerator queue = new(
            options.Seed,
            options.QueueItems,
            isSonarr: true,
            options.Items,
            options.EpisodesPerSeries,
            options.Client);
        return new TorrentDataGenerator(
            options.Seed,
            options.TorrentCount,
            options.TorrentFiles,
            options.BlockedFileShare,
            queue);
    }

    public static int EffectiveQueueItems(DriverOptions options)
    {
        return Math.Min(options.QueueItems, options.TorrentCount);
    }

    public static int CountQueueLimitItems(TorrentDataGenerator generator, int effectiveItems)
    {
        return generator
            .GenerateTorrents()
            .Count(torrent => torrent.Index < effectiveItems
                && torrent.Profile is TorrentLoadProfile.StalledDownloading or TorrentLoadProfile.SlowDownloading);
    }

    public static int CountQueueStrikes(TorrentDataGenerator generator, int effectiveItems)
    {
        return CountQueueLimitItems(generator, effectiveItems) * QueueMaxStrikes;
    }

    public static int CountBlockedTorrents(TorrentDataGenerator generator, int effectiveItems)
    {
        int count = 0;
        foreach (TorrentData torrent in generator.GenerateTorrents().Where(torrent => torrent.Index < effectiveItems))
        {
            if (generator.GenerateFiles(torrent.Index).Any(file => generator.IsFileBlocked(torrent.Index, file.Index)))
            {
                count++;
            }
        }

        return count;
    }

    public static int CountBlockedFiles(TorrentDataGenerator generator, int effectiveItems)
    {
        int count = 0;
        foreach (TorrentData torrent in generator.GenerateTorrents().Where(torrent => torrent.Index < effectiveItems))
        {
            count += generator.GenerateFiles(torrent.Index).Count(file => generator.IsFileBlocked(torrent.Index, file.Index));
        }

        return count;
    }

    public static int CountUnblockedFiles(TorrentDataGenerator generator, int effectiveItems)
    {
        int total = effectiveItems * generator.FilesPerTorrent;
        return total - CountBlockedFiles(generator, effectiveItems);
    }

    public static int CountSeedingCleanups(TorrentDataGenerator generator)
    {
        return CountSeedingCleanups(generator, DownloadClientTypeName.qBittorrent);
    }

    public static int CountSeedingCleanups(TorrentDataGenerator generator, DownloadClientTypeName client)
    {
        bool tagsSupported = client is DownloadClientTypeName.qBittorrent or DownloadClientTypeName.Transmission;
        bool trackersSupported = client is not DownloadClientTypeName.Amule;

        int count = 0;
        foreach (TorrentData torrent in generator.GenerateTorrents().Where(torrent => torrent.IsCompleted))
        {
            foreach (SeedingRuleDescription rule in SeedingRules.OrderBy(rule => rule.Priority))
            {
                if (!Matches(torrent, rule, tagsSupported, trackersSupported))
                {
                    continue;
                }

                if (ReachesCleanupThreshold(torrent, rule))
                {
                    count++;
                }

                break;
            }
        }

        return count;
    }

    public static object BuildSeedingRulePayload(SeedingRuleDescription rule)
    {
        return BuildSeedingRulePayload(rule, DownloadClientTypeName.qBittorrent);
    }

    public static object BuildSeedingRulePayload(SeedingRuleDescription rule, DownloadClientTypeName client)
    {
        return new
        {
            name = rule.Name,
            categories = rule.Categories,
            trackerPatterns = client == DownloadClientTypeName.Amule ? Array.Empty<string>() : rule.TrackerPatterns,
            tagsAny = rule.TagsAny,
            tagsAll = rule.TagsAll,
            priority = rule.Priority,
            privacyType = "Public",
            maxRatio = rule.MaxRatio,
            minSeedTime = rule.MinSeedTime,
            maxSeedTime = rule.MaxSeedTime,
            minSeeders = 0,
            maxInactiveDays = -1,
            deleteSourceFiles = true,
            action = "Delete",
        };
    }

    private static bool Matches(TorrentData torrent, SeedingRuleDescription rule, bool tagsSupported, bool trackersSupported)
    {
        if (torrent.IsPrivate)
        {
            return false;
        }

        if (!rule.Categories.Any(category => string.Equals(category, torrent.Category, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (trackersSupported
            && rule.TrackerPatterns.Count > 0
            && !rule.TrackerPatterns.Any(pattern => torrent.TrackerDomain.EndsWith(pattern, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (tagsSupported
            && rule.TagsAny.Count > 0
            && !rule.TagsAny.Any(tag => torrent.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (tagsSupported
            && rule.TagsAll.Count > 0
            && !rule.TagsAll.All(tag => torrent.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase)))
        {
            return false;
        }

        return true;
    }

    private static bool ReachesCleanupThreshold(TorrentData torrent, SeedingRuleDescription rule)
    {
        if (rule.MaxRatio >= 0)
        {
            if (rule.MinSeedTime > 0 && torrent.SeedingTimeSeconds < rule.MinSeedTime * 3600)
            {
                return false;
            }

            if (torrent.Ratio < rule.MaxRatio)
            {
                return false;
            }

            return true;
        }

        if (rule.MaxSeedTime >= 0)
        {
            return rule.MaxSeedTime == 0 || torrent.SeedingTimeSeconds >= rule.MaxSeedTime * 3600;
        }

        return false;
    }
}
