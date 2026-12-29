using Cleanuparr.StressTests.Common;

namespace Cleanuparr.StressTests.Generators;

/// <summary>
/// Deterministic qBittorrent torrents derived from the queue records of the mock arr.
/// Every torrent index maps to the queue record at the same index, so download ids match.
/// </summary>
public class TorrentDataGenerator
{
    private const string SavePath = "/downloads";
    private const string BlockedToken = "sample";
    private const string FileExtension = ".mkv";

    private readonly int _seed;
    private readonly int _offset;
    private readonly int _itemCount;
    private readonly int _filesPerTorrent;
    private readonly double _blockedFileShare;
    private readonly QueueDataGenerator _queue;
    private readonly Dictionary<string, long> _indexByHash;

    public TorrentDataGenerator(
        int seed,
        int torrentCount,
        int filesPerTorrent,
        double blockedFileShare,
        QueueDataGenerator queue,
        int offset = 0,
        int? count = null)
    {
        int resolvedCount = count ?? (torrentCount - offset);
        if (offset < 0 || resolvedCount < 0 || offset + resolvedCount > torrentCount)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "torrent partition is outside the torrent count");
        }

        _seed = seed;
        _offset = offset;
        _itemCount = resolvedCount;
        _filesPerTorrent = filesPerTorrent;
        _blockedFileShare = blockedFileShare;
        _queue = queue;
        _indexByHash = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        for (long index = offset; index < offset + resolvedCount; index++)
        {
            _indexByHash[queue.GetDownloadId(index)] = index;
        }
    }

    public int TorrentCount => _itemCount;

    public int FilesPerTorrent => _filesPerTorrent;

    public double BlockedFileShare => _blockedFileShare;

    public virtual IEnumerable<TorrentData> GenerateTorrents()
    {
        for (long index = _offset; index < _offset + _itemCount; index++)
        {
            yield return GenerateTorrent(index);
        }
    }

    public TorrentData? FindTorrent(string hash)
    {
        if (!_indexByHash.TryGetValue(hash, out long index))
        {
            return null;
        }

        return GenerateTorrent(index);
    }

    public TorrentData? FindTorrentByIndex(long index)
    {
        if (index < _offset || index >= _offset + _itemCount)
        {
            return null;
        }

        return GenerateTorrent(index);
    }

    public TorrentData GenerateTorrent(long index)
    {
        DeterministicRandom random = DeterministicRandom.Create(_seed, "torrent", index);
        TorrentLoadProfile profile = GetProfile(index);
        bool isCompleted = profile is TorrentLoadProfile.Seeding or TorrentLoadProfile.StalledSeeding;
        IReadOnlyList<TorrentFileData> files = GenerateFiles(index);
        long totalSize = files.Sum(file => file.Size);
        double progress = GetProgress(profile, ref random);
        long downloaded = (long)Math.Round(totalSize * progress);
        DateTimeOffset addedOn = GeneratorTimeline.PastDate(ref random, 365);
        long seedingTimeSeconds = isCompleted ? random.NextInt(0, 48 * 3600) : 0;
        DateTimeOffset completedOn = isCompleted ? addedOn.AddSeconds(seedingTimeSeconds) : addedOn;
        int categorySlot = random.NextInt(3);
        int tagSlot = random.NextInt(2);
        int trackerSlot = random.NextInt(2);
        string trackerDomain = $"tracker-{trackerSlot}.stress.test";

        return new TorrentData(
            index,
            _queue.GetDownloadId(index),
            _queue.GenerateRecord(index).Title,
            profile,
            progress,
            totalSize,
            downloaded,
            GetDownloadSpeed(profile),
            Math.Round(random.NextDouble() * 3.0, 2),
            GetEtaSeconds(profile),
            seedingTimeSeconds,
            addedOn,
            isCompleted ? completedOn : null,
            completedOn,
            $"stress-cat-{categorySlot}",
            [$"stress-tag-{tagSlot}"],
            $"https://{trackerDomain}/announce",
            trackerDomain,
            false,
            SavePath);
    }

    public IReadOnlyList<TorrentFileData> GenerateFiles(long torrentIndex)
    {
        List<TorrentFileData> files = new(_filesPerTorrent);
        for (int fileIndex = 0; fileIndex < _filesPerTorrent; fileIndex++)
        {
            DeterministicRandom random = DeterministicRandom.Create(_seed, "torrent-file", torrentIndex, fileIndex);
            bool blocked = IsFileBlocked(torrentIndex, fileIndex);
            string folder = TorrentFolder(torrentIndex);
            string name = blocked
                ? $"{folder}/{BlockedToken}-{fileIndex:D3}{FileExtension}"
                : $"{folder}/file-{fileIndex:D3}{FileExtension}";
            long size = (100L + random.NextInt(0, 1500)) * 1024L * 1024L;
            files.Add(new TorrentFileData(fileIndex, name, size));
        }

        return files;
    }

    public bool IsFileBlocked(long torrentIndex, int fileIndex)
    {
        DeterministicRandom random = DeterministicRandom.Create(_seed, "torrent-file-blocked", torrentIndex, fileIndex);
        return random.NextBool(_blockedFileShare);
    }

    public static string TorrentFolder(long torrentIndex)
    {
        return $"torrent-{torrentIndex:D4}";
    }

    public static IReadOnlyList<string> GenerateBlocklist()
    {
        return [$"*{BlockedToken}*"];
    }

    public static string GetState(TorrentLoadProfile profile) => profile switch
    {
        TorrentLoadProfile.StalledDownloading => "stalledDL",
        TorrentLoadProfile.SlowDownloading => "downloading",
        TorrentLoadProfile.HealthyDownloading => "downloading",
        TorrentLoadProfile.Seeding => "uploading",
        TorrentLoadProfile.StalledSeeding => "stalledUP",
        _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, null),
    };

    private TorrentLoadProfile GetProfile(long index)
    {
        int shift = ((_seed % 5) + 5) % 5;
        return ((index + shift) % 5) switch
        {
            0 => TorrentLoadProfile.StalledDownloading,
            1 => TorrentLoadProfile.SlowDownloading,
            2 => TorrentLoadProfile.HealthyDownloading,
            3 => TorrentLoadProfile.Seeding,
            _ => TorrentLoadProfile.StalledSeeding,
        };
    }

    private static double GetProgress(TorrentLoadProfile profile, ref DeterministicRandom random)
    {
        return profile switch
        {
            TorrentLoadProfile.StalledDownloading => 0.1 + random.NextDouble() * 0.7,
            TorrentLoadProfile.SlowDownloading => 0.1 + random.NextDouble() * 0.7,
            TorrentLoadProfile.HealthyDownloading => 0.1 + random.NextDouble() * 0.7,
            _ => 1.0,
        };
    }

    private static int GetDownloadSpeed(TorrentLoadProfile profile)
    {
        return profile switch
        {
            TorrentLoadProfile.SlowDownloading => 64 * 1024,
            TorrentLoadProfile.HealthyDownloading => 8 * 1024 * 1024,
            _ => 0,
        };
    }

    private static long GetEtaSeconds(TorrentLoadProfile profile)
    {
        return profile switch
        {
            TorrentLoadProfile.SlowDownloading => 48 * 3600,
            TorrentLoadProfile.HealthyDownloading => 120,
            _ => 0,
        };
    }
}
