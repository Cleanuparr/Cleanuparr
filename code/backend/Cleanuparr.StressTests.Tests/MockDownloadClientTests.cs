using Cleanuparr.Domain.Entities.Amule.Response;
using Cleanuparr.Domain.Entities.Deluge.Response;
using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Domain.Entities.Sabnzbd;
using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient.Amule;
using Cleanuparr.Infrastructure.Features.DownloadClient.Deluge;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Cleanuparr.Infrastructure.Features.DownloadClient.Sabnzbd;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.StressTests.Generators;
using Cleanuparr.StressTests.Mock;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using QBittorrent.Client;
using QBitTorrentInfo = QBittorrent.Client.TorrentInfo;
using Shouldly;
using Transmission.API.RPC;
using Transmission.API.RPC.Entity;

namespace Cleanuparr.StressTests.Tests;

public sealed class MockDownloadClientTests
{
    private const int Seed = 42;
    private const int TorrentCount = 12;
    private const int FilesPerTorrent = 4;
    private const int LibraryItems = 100;

    [Fact]
    public async Task QBittorrent_mock_answers_list_lookup_files_and_hash_filter()
    {
        (MockArrServer server, TorrentDataGenerator generator, QueueDataGenerator queue) = await Start(DownloadClientTypeName.qBittorrent);
        await using (server)
        {
            using HttpClient http = CreateHttpClient();
            using QBittorrentClient client = new(http, BaseUri(server));
            await client.LoginAsync("stress", "stress");
            List<TorrentData> expected = generator.GenerateTorrents().ToList();
            string hash = expected[0].Hash;

            IReadOnlyList<QBitTorrentInfo>? all = await client.GetTorrentListAsync();
            TorrentProperties? properties = await client.GetTorrentPropertiesAsync(hash);
            IReadOnlyList<TorrentContent>? contents = await client.GetTorrentContentsAsync(hash);
            IReadOnlyList<QBitTorrentInfo>? filtered = await client.GetTorrentListAsync(new TorrentListQuery { Hashes = [hash] });

            all.ShouldNotBeNull();
            all.Count.ShouldBe(TorrentCount);
            properties.ShouldNotBeNull();
            contents.ShouldNotBeNull();
            contents.Count.ShouldBe(FilesPerTorrent);
            filtered.ShouldNotBeNull();
            filtered.Count.ShouldBe(1);
            filtered[0].Hash.ShouldBe(hash);
        }
    }

    [Fact]
    public async Task Transmission_mock_answers_session_list_lookup_and_files()
    {
        (MockArrServer server, TorrentDataGenerator generator, QueueDataGenerator queue) = await Start(DownloadClientTypeName.Transmission);
        await using (server)
        {
            using HttpClient http = CreateHttpClient();
            Client client = new(http, new Uri(BaseUri(server), "rpc").ToString());
            string[] fields =
            [
                TorrentFields.FILES,
                TorrentFields.FILE_STATS,
                TorrentFields.HASH_STRING,
                TorrentFields.ID,
                TorrentFields.ETA,
                TorrentFields.NAME,
                TorrentFields.STATUS,
                TorrentFields.IS_PRIVATE,
                TorrentFields.DOWNLOADED_EVER,
                TorrentFields.DOWNLOAD_DIR,
                TorrentFields.SECONDS_SEEDING,
                TorrentFields.TRACKER_STATS,
                TorrentFields.UPLOAD_RATIO,
                TorrentFields.TRACKERS,
                TorrentFields.RATE_DOWNLOAD,
                TorrentFields.TOTAL_SIZE,
                TorrentFields.LABELS,
                TorrentFields.IS_FINISHED,
                TorrentFields.ADDED_DATE,
                TorrentFields.ERROR,
                TorrentFields.ERROR_STRING,
            ];
            List<TorrentData> expected = generator.GenerateTorrents().ToList();
            string hash = expected[0].Hash;

            SessionInfo? session = await client.GetSessionInformationAsync();
            TransmissionTorrents? all = await client.TorrentGetAsync(fields);
            TransmissionTorrents? single = await client.TorrentGetAsync(fields, hash);

            session.ShouldNotBeNull();
            all.ShouldNotBeNull();
            all!.Torrents!.Length.ShouldBe(TorrentCount);
            single.ShouldNotBeNull();
            single!.Torrents!.Length.ShouldBe(1);
            Transmission.API.RPC.Entity.TorrentInfo torrent = single.Torrents[0];
            torrent.HashString.ShouldBe(hash);
            torrent.Files!.Length.ShouldBe(FilesPerTorrent);
            torrent.FileStats!.Length.ShouldBe(FilesPerTorrent);
            torrent.Trackers!.Length.ShouldBe(1);
        }
    }

    [Fact]
    public async Task Deluge_mock_answers_login_list_status_files_and_id_filter()
    {
        (MockArrServer server, TorrentDataGenerator generator, QueueDataGenerator queue) = await Start(DownloadClientTypeName.Deluge);
        await using (server)
        {
            using HttpClient http = CreateHttpClient();
            DownloadClientConfig config = Config(DownloadClientTypeName.Deluge, BaseUri(server), password: "stress");
            DelugeClient client = new(config, http);
            List<TorrentData> expected = generator.GenerateTorrents().ToList();
            string hash = expected[0].Hash;

            bool loggedIn = await client.LoginAsync();
            bool connected = await client.IsConnected();
            List<DownloadStatus>? all = await client.GetStatusForAllTorrents();
            DownloadStatus? single = await client.GetTorrentStatus(hash);
            DelugeContents? files = await client.GetTorrentFiles(hash);
            Dictionary<string, DownloadStatus>? filtered = await client.SendRequest<Dictionary<string, DownloadStatus>?>(
                "core.get_torrents_status",
                new Dictionary<string, object?> { ["id"] = new[] { hash } },
                new[] { "hash", "name", "state", "is_finished", "total_size", "ratio", "eta", "seeding_time", "label", "download_location" });

            loggedIn.ShouldBeTrue();
            connected.ShouldBeTrue();
            all.ShouldNotBeNull();
            all.Count.ShouldBe(TorrentCount);
            single.ShouldNotBeNull();
            single.Hash.ShouldBe(hash);
            files.ShouldNotBeNull();
            Flatten(files).Count.ShouldBe(FilesPerTorrent);
            filtered.ShouldNotBeNull();
            filtered.Count.ShouldBe(1);
            filtered.ContainsKey(hash).ShouldBeTrue();
        }
    }

    [Fact]
    public async Task Sabnzbd_mock_answers_queue_history_and_nzo_filter()
    {
        (MockArrServer server, TorrentDataGenerator generator, QueueDataGenerator queue) = await Start(DownloadClientTypeName.Sabnzbd);
        await using (server)
        {
            using HttpClient http = CreateHttpClient();
            DownloadClientConfig config = Config(DownloadClientTypeName.Sabnzbd, BaseUri(server), apiKey: "stress");
            SabnzbdClient client = new(config, http);
            List<TorrentData> expected = generator.GenerateTorrents().ToList();
            TorrentData active = expected.First(torrent => !torrent.IsCompleted);
            TorrentData completed = expected.First(torrent => torrent.IsCompleted);

            await client.ValidateApiKeyAsync();
            SabnzbdQueueData? queueData = await client.GetQueueAsync();
            SabnzbdHistoryData? history = await client.GetHistoryAsync();
            SabnzbdQueueData? filteredQueue = await client.GetQueueAsync(active.Hash);
            SabnzbdHistoryData? filteredHistory = await client.GetHistoryAsync(completed.Hash);
            string? downloadDir = await client.GetDownloadDirAsync();
            string? completeDir = await client.GetCompleteDirAsync();

            queueData.ShouldNotBeNull();
            queueData.Slots!.Count.ShouldBe(expected.Count(torrent => !torrent.IsCompleted));
            history.ShouldNotBeNull();
            history.Slots!.Count.ShouldBe(expected.Count(torrent => torrent.IsCompleted));
            filteredQueue.ShouldNotBeNull();
            filteredQueue.Slots!.Count.ShouldBe(1);
            filteredQueue.Slots[0].NzoId.ShouldBe(active.Hash);
            filteredHistory.ShouldNotBeNull();
            filteredHistory.Slots!.Count.ShouldBe(1);
            filteredHistory.Slots[0].NzoId.ShouldBe(completed.Hash);
            filteredHistory.Slots[0].Storage.ShouldNotBeNullOrEmpty();
            downloadDir.ShouldBe("/downloads/incomplete");
            completeDir.ShouldBe("/downloads/complete");
        }
    }

    [Fact]
    public async Task UTorrent_mock_answers_login_list_lookup_and_files()
    {
        (MockArrServer server, TorrentDataGenerator generator, QueueDataGenerator queue) = await Start(DownloadClientTypeName.uTorrent);
        await using (server)
        {
            using HttpClient http = CreateHttpClient();
            DownloadClientConfig config = Config(DownloadClientTypeName.uTorrent, BaseUri(server), username: "stress", password: "stress");
            using MemoryCache cache = new(new MemoryCacheOptions());
            UTorrentHttpService httpService = new(http, config, NullLogger<UTorrentHttpService>.Instance);
            UTorrentAuthenticator authenticator = new(cache, httpService, config, NullLogger<UTorrentAuthenticator>.Instance, TimeProvider.System);
            UTorrentClient client = new(
                config,
                authenticator,
                httpService,
                new UTorrentResponseParser(NullLogger<UTorrentResponseParser>.Instance),
                NullLogger<UTorrentClient>.Instance);
            List<TorrentData> expected = generator.GenerateTorrents().ToList();
            string hash = expected[0].Hash;

            bool loggedIn = await client.LoginAsync();
            List<UTorrentItem> all = await client.GetTorrentsAsync();
            UTorrentItem? single = await client.GetTorrentAsync(hash);
            UTorrentProperties? properties = await client.GetTorrentPropertiesAsync(hash);
            List<UTorrentFile>? files = await client.GetTorrentFilesAsync(hash);
            List<string> labels = await client.GetLabelsAsync();

            loggedIn.ShouldBeTrue();
            all.Count.ShouldBe(TorrentCount);
            single.ShouldNotBeNull();
            single.Hash.ShouldBe(hash);
            properties.ShouldNotBeNull();
            properties.TrackerList.ShouldContain(expected[0].TrackerUrl);
            files.ShouldNotBeNull();
            files.Count.ShouldBe(FilesPerTorrent);
            labels.ShouldContain("stress-cat-0");
            ShouldKeepSeedingTimes(expected, all.ToDictionary(item => item.Hash, item => item.DateCompletedDateTime));
        }
    }

    [Fact]
    public async Task RTorrent_mock_answers_version_list_lookup_files_and_trackers()
    {
        (MockArrServer server, TorrentDataGenerator generator, QueueDataGenerator queue) = await Start(DownloadClientTypeName.rTorrent);
        await using (server)
        {
            using HttpClient http = CreateHttpClient();
            DownloadClientConfig config = Config(DownloadClientTypeName.rTorrent, new Uri(BaseUri(server), "RPC2"));
            RTorrentClient client = new(config, http);
            List<TorrentData> expected = generator.GenerateTorrents().ToList();
            string hash = expected[0].Hash;

            string version = await client.GetVersionAsync();
            List<RTorrentTorrent> all = await client.GetAllTorrentsAsync();
            RTorrentTorrent? single = await client.GetTorrentAsync(hash);
            List<RTorrentFile> files = await client.GetTorrentFilesAsync(hash);
            List<string> trackers = await client.GetTrackersAsync(hash);

            version.ShouldBe("0.13.8");
            all.Count.ShouldBe(TorrentCount);
            single.ShouldNotBeNull();
            single.Hash.ShouldBe(hash);
            single.Name.ShouldBe(expected[0].Name);
            files.Count.ShouldBe(FilesPerTorrent);
            trackers.ShouldContain(expected[0].TrackerUrl);
            ShouldKeepSeedingTimes(expected, all.ToDictionary(
                item => item.Hash,
                item => item.TimestampFinished > 0 ? DateTimeOffset.FromUnixTimeSeconds(item.TimestampFinished) : (DateTimeOffset?)null));
        }
    }

    [Fact]
    public async Task Amule_mock_answers_login_lists_and_shared_hash_lookup()
    {
        (MockArrServer server, TorrentDataGenerator generator, QueueDataGenerator queue) = await Start(DownloadClientTypeName.Amule);
        await using (server)
        {
            using HttpClient http = CreateHttpClient();
            DownloadClientConfig config = Config(DownloadClientTypeName.Amule, BaseUri(server), password: "stress");
            AmuleClient client = new(config, http, TimeProvider.System);
            List<TorrentData> expected = generator.GenerateTorrents().ToList();
            TorrentData completed = expected.First(torrent => torrent.IsCompleted);

            await client.LoginAsync();
            AmuleHealthResponse? health = await client.GetHealthAsync();
            AmuleVersionResponse? version = await client.GetVersionAsync();
            List<AmuleDownload>? downloads = await client.GetDownloadsAsync();
            List<AmuleSharedFile>? shared = await client.GetSharedAsync();
            AmuleSharedFileDetail? detail = await client.GetSharedFileAsync(completed.Hash);
            AmulePreferencesResponse? preferences = await client.GetPreferencesAsync();
            List<AmuleCategory>? categories = await client.GetCategoriesAsync();

            health!.EcConnected.ShouldBeTrue();
            version!.AmuleapiVersion.ShouldBe("3.2.0");
            downloads!.Count.ShouldBe(expected.Count(torrent => !torrent.IsCompleted));
            shared!.Count.ShouldBe(expected.Count(torrent => torrent.IsCompleted));
            detail.ShouldNotBeNull();
            detail.Hash.ShouldBe(completed.Hash);
            detail.Directory.ShouldNotBeNullOrEmpty();
            preferences!.Directories!.TempPath.ShouldBe("/downloads/temp");
            categories!.Count.ShouldBe(3);
        }
    }

    private static async Task<(MockArrServer Server, TorrentDataGenerator Generator, QueueDataGenerator Queue)> Start(DownloadClientTypeName client)
    {
        SonarrDataGenerator sonarr = new(Seed, LibraryItems);
        RadarrDataGenerator radarr = new(Seed, LibraryItems);
        EpisodeDataGenerator episodes = new(Seed, 10, LibraryItems);
        QueueDataGenerator sonarrQueue = new(Seed, TorrentCount, isSonarr: true, LibraryItems, 10, client);
        QueueDataGenerator radarrQueue = new(Seed, TorrentCount, isSonarr: false, LibraryItems, 10, client);
        TorrentDataGenerator torrents = new(Seed, TorrentCount, FilesPerTorrent, 0.25, sonarrQueue);
        MockArrServer server = await MockArrServer.StartAsync(sonarr, radarr, episodes, sonarrQueue, radarrQueue, torrents, 0, client);
        return (server, torrents, sonarrQueue);
    }

    private static HttpClient CreateHttpClient()
    {
        return new HttpClient(new HttpClientHandler { UseProxy = false });
    }

    private static Uri BaseUri(MockArrServer server)
    {
        UriBuilder builder = new(server.BaseAddress)
        {
            Host = "127.0.0.1",
        };
        return builder.Uri;
    }

    private static DownloadClientConfig Config(
        DownloadClientTypeName client,
        Uri host,
        string? username = null,
        string? password = null,
        string? apiKey = null)
    {
        return new DownloadClientConfig
        {
            Name = client.ToString(),
            TypeName = client,
            Type = client.ClientType(),
            Host = host,
            Username = username,
            Password = password,
            ApiKey = apiKey,
        };
    }

    private static List<DelugeFileOrDirectory> Flatten(DelugeContents contents)
    {
        List<DelugeFileOrDirectory> files = [];
        Collect(contents.Contents, files);
        return files;
    }

    private static void Collect(Dictionary<string, DelugeFileOrDirectory>? nodes, List<DelugeFileOrDirectory> files)
    {
        if (nodes is null)
        {
            return;
        }

        foreach (DelugeFileOrDirectory node in nodes.Values)
        {
            if (node.Type == "file")
            {
                files.Add(node);
            }
            else
            {
                Collect(node.Contents, files);
            }
        }
    }

    private static void ShouldKeepSeedingTimes(List<TorrentData> expected, Dictionary<string, DateTimeOffset?> completedByHash)
    {
        List<TorrentData> completed = expected.Where(torrent => torrent.IsCompleted).ToList();
        completed.ShouldNotBeEmpty();
        completedByHash.Count(pair => pair.Value is not null).ShouldBe(completed.Count);
        foreach (TorrentData torrent in completed)
        {
            double seconds = (DateTimeOffset.UtcNow - completedByHash[torrent.Hash]!.Value).TotalSeconds;
            seconds.ShouldBe(torrent.SeedingTimeSeconds, 60);
        }
    }
}
