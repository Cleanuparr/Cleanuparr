using Cleanuparr.StressTests.Generators;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class TorrentDataGeneratorTests
{
    [Fact]
    public void Torrent_hashes_match_the_arr_queue_download_ids()
    {
        QueueDataGenerator sonarrQueue = new(42, 20, isSonarr: true, 100, 10);
        QueueDataGenerator radarrQueue = new(42, 20, isSonarr: false, 100, 10);
        TorrentDataGenerator torrents = new(42, 20, 4, 0.25, sonarrQueue);

        IReadOnlyList<TorrentData> generated = torrents.GenerateTorrents().ToList();

        for (int i = 0; i < generated.Count; i++)
        {
            generated[i].Hash.ShouldBe(sonarrQueue.GenerateRecord(i).DownloadId);
            generated[i].Hash.ShouldBe(radarrQueue.GenerateRecord(i).DownloadId);
        }
    }

    [Fact]
    public void Same_seed_produces_identical_torrents_and_files()
    {
        QueueDataGenerator queue = new(7, 15, isSonarr: true, 100, 10);
        TorrentDataGenerator first = new(7, 15, 3, 0.25, queue);
        TorrentDataGenerator second = new(7, 15, 3, 0.25, queue);

        TorrentData firstTorrent = first.GenerateTorrent(4);
        TorrentData secondTorrent = second.GenerateTorrent(4);

        System.Text.Json.JsonSerializer.Serialize(firstTorrent).ShouldBe(System.Text.Json.JsonSerializer.Serialize(secondTorrent));
        first.GenerateFiles(4).ShouldBe(second.GenerateFiles(4));
        first.GenerateTorrent(4).Profile.ShouldBe(second.GenerateTorrent(4).Profile);
    }

    [Fact]
    public void Profiles_cover_stalled_slow_healthy_and_seeding_torrents()
    {
        QueueDataGenerator queue = new(42, 20, isSonarr: true, 100, 10);
        TorrentDataGenerator torrents = new(42, 20, 4, 0.25, queue);

        List<TorrentData> generated = torrents.GenerateTorrents().ToList();

        generated.Count(torrent => torrent.Profile is TorrentLoadProfile.StalledDownloading or TorrentLoadProfile.SlowDownloading).ShouldBe(8);
        generated.Count(torrent => torrent.Profile is TorrentLoadProfile.HealthyDownloading).ShouldBe(4);
        generated.Count(torrent => torrent.IsCompleted).ShouldBe(8);
        generated.First(torrent => torrent.Profile is TorrentLoadProfile.SlowDownloading).DownloadSpeed.ShouldBeGreaterThan(0);
        generated.First(torrent => torrent.Profile is TorrentLoadProfile.StalledDownloading).DownloadSpeed.ShouldBe(0);
    }

    [Fact]
    public void Blocked_share_controls_sample_file_names()
    {
        QueueDataGenerator queue = new(42, 20, isSonarr: true, 100, 10);
        TorrentDataGenerator none = new(42, 20, 4, 0.0, queue);
        TorrentDataGenerator all = new(42, 20, 4, 1.0, queue);
        TorrentDataGenerator quarter = new(42, 20, 4, 0.25, queue);

        none.GenerateTorrents()
            .SelectMany(torrent => none.GenerateFiles(torrent.Index))
            .ShouldAllBe(file => !file.Name.Contains("sample"));
        all.GenerateTorrents()
            .SelectMany(torrent => all.GenerateFiles(torrent.Index))
            .ShouldAllBe(file => file.Name.Contains("sample"));
        List<TorrentFileData> quarterFiles = quarter.GenerateTorrents()
            .SelectMany(torrent => quarter.GenerateFiles(torrent.Index))
            .ToList();
        quarterFiles.Count(file => file.Name.Contains("sample")).ShouldBeGreaterThan(0);
        quarterFiles.Count(file => !file.Name.Contains("sample")).ShouldBeGreaterThan(0);
    }
}
