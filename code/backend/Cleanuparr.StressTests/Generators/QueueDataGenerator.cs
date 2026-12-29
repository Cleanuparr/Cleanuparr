using Cleanuparr.Domain.Entities.Arr.Queue;
using Cleanuparr.Domain.Enums;
using Cleanuparr.StressTests.Common;

namespace Cleanuparr.StressTests.Generators;

/// <summary>
/// Deterministic generator for one *arr instance's download queue.
/// </summary>
public sealed class QueueDataGenerator
{
    private readonly int _seed;
    private readonly int _queueSize;
    private readonly int _offset;
    private readonly int _count;
    private readonly bool _isSonarr;
    private readonly int _librarySize;
    private readonly int _episodesPerSeries;
    private readonly DownloadClientTypeName _client;

    public QueueDataGenerator(
        int seed,
        int queueSize,
        bool isSonarr,
        int librarySize,
        int episodesPerSeries,
        DownloadClientTypeName client = DownloadClientTypeName.qBittorrent,
        int offset = 0,
        int? count = null)
    {
        int resolvedCount = count ?? (queueSize - offset);
        if (offset < 0 || resolvedCount < 0 || offset + resolvedCount > queueSize)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "queue partition is outside the queue size");
        }

        _seed = seed;
        _queueSize = queueSize;
        _offset = offset;
        _count = resolvedCount;
        _isSonarr = isSonarr;
        _librarySize = librarySize;
        _episodesPerSeries = episodesPerSeries;
        _client = client;
    }

    public int QueueSize => _count;

    public QueueListResponse GeneratePage(int page, int pageSize)
    {
        if (page < 1)
        {
            page = 1;
        }

        if (pageSize < 1)
        {
            pageSize = 200;
        }

        long start = (long)(page - 1) * pageSize;
        if (start >= _count)
        {
            return new QueueListResponse { TotalRecords = _count, Records = [] };
        }

        int count = (int)Math.Min(pageSize, _count - start);
        List<QueueRecord> records = new(count);
        for (int i = 0; i < count; i++)
        {
            records.Add(GenerateRecord(_offset + start + i));
        }

        return new QueueListResponse { TotalRecords = _count, Records = records };
    }

    public QueueRecord GenerateRecord(long index)
    {
        DeterministicRandom random = DeterministicRandom.Create(_seed, _isSonarr ? "sonarr-queue" : "radarr-queue", index);
        long libraryItem = _librarySize > 0 ? index % _librarySize + 1 : 0;
        string[] states = ["downloading", "importing", "importPending", "importBlocked", "completed"];
        string state = states[random.NextInt(states.Length)];
        bool downloading = state is "downloading" or "importing" or "importPending" or "importBlocked";
        string releaseTitle = _isSonarr
            ? $"Show {libraryItem} S{1 + random.NextInt(5):D2}E{1 + (int)(index % Math.Max(1, _episodesPerSeries)):D2} 1080p WEB-DL DDP5.1 H.264-STRESS"
            : $"Movie {libraryItem} ({2020 + random.NextInt(6)}) 1080p WEB-DL DDP5.1 H.264-STRESS";

        return new QueueRecord
        {
            Id = index + 1,
            Title = releaseTitle,
            DownloadId = GetDownloadId(index),
            Status = downloading ? "downloading" : "completed",
            TrackedDownloadStatus = downloading ? "ok" : string.Empty,
            TrackedDownloadState = state,
            SizeLeft = downloading ? random.NextInt(1, 50_000) * 1024L : 0,
            DownloadClient = _client.ToString(),
            Protocol = _client == DownloadClientTypeName.Sabnzbd ? "usenet" : "torrent",
            SeriesId = _isSonarr ? libraryItem : 0,
            EpisodeId = _isSonarr && _episodesPerSeries > 0
                ? libraryItem * 10000 + (index % _episodesPerSeries) + 1
                : 0,
            SeasonNumber = _isSonarr ? 1 + random.NextInt(5) : 0,
            MovieId = _isSonarr ? 0 : libraryItem,
        };
    }

    public string GetDownloadId(long index)
    {
        DeterministicRandom random = DeterministicRandom.Create(_seed, "queue-download-id", index);
        return _client switch
        {
            DownloadClientTypeName.Sabnzbd => "SABnzbd_nzo_" + random.NextHex(4),
            DownloadClientTypeName.Amule => random.NextHex(16),
            _ => random.NextHex(20),
        };
    }
}
