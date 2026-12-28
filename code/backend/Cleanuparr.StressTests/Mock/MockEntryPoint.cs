using System.Runtime.InteropServices;
using Cleanuparr.Domain.Enums;
using Cleanuparr.StressTests.Common;
using Cleanuparr.StressTests.Generators;

namespace Cleanuparr.StressTests.Mock;

public static class MockEntryPoint
{
    public static async Task<int> RunAsync()
    {
        int port = ReadInt("STRESS_MOCK_PORT", 9100);
        int seed = ReadInt("STRESS_SEED", 42);
        DownloadClientTypeName client = ReadClient();
        LibrarySizes sizes = LibrarySizes.Resolve(
            Environment.GetEnvironmentVariable("STRESS_LIBRARY"),
            torrents: ReadNullableInt("STRESS_ITEMS_TORRENTS"),
            filesPerTorrent: ReadNullableInt("STRESS_ITEMS_TORRENT_FILES"),
            movies: ReadNullableInt("STRESS_ITEMS_MOVIES") ?? ReadNullableInt("STRESS_MOVIES"),
            series: ReadNullableInt("STRESS_ITEMS_SERIES") ?? ReadNullableInt("STRESS_SERIES"),
            episodesPerSeries: ReadNullableInt("STRESS_ITEMS_EPISODES") ?? ReadNullableInt("STRESS_EPISODES_PER_SERIES"),
            queueRecords: ReadNullableInt("STRESS_ITEMS_QUEUE"));

        int series = sizes.Series;
        int movies = sizes.Movies;
        int episodesPerSeries = sizes.EpisodesPerSeries;
        int queueSize = sizes.QueueRecords;
        int torrents = sizes.Torrents;
        int filesPerTorrent = sizes.FilesPerTorrent;
        double blockedFileShare = ReadDouble("STRESS_BLOCKED_FILE_SHARE", 0.25);

        SonarrDataGenerator sonarr = new(seed, series);
        RadarrDataGenerator radarr = new(seed, movies);
        EpisodeDataGenerator episodes = new(seed, episodesPerSeries, series);
        QueueDataGenerator sonarrQueue = new(seed, queueSize, isSonarr: true, series, episodesPerSeries, client);
        QueueDataGenerator radarrQueue = new(seed, queueSize, isSonarr: false, movies, episodesPerSeries, client);
        TorrentDataGenerator torrentGenerator = new(seed, torrents, filesPerTorrent, blockedFileShare, sonarrQueue);

        await using MockArrServer server = await MockArrServer.StartAsync(
            sonarr, radarr, episodes, sonarrQueue, radarrQueue, torrentGenerator, port, client);

        await Console.Out.WriteLineAsync($"mock-arr listening on :{port} (client={client}, series={series}, movies={movies}, eps/series={episodesPerSeries}, queue={queueSize}, torrents={torrents}, files/torrent={filesPerTorrent}, blockedShare={blockedFileShare}, seed={seed})");

        TaskCompletionSource stop = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using PosixSignalRegistration sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            stop.TrySetResult();
        });
        using PosixSignalRegistration sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, context =>
        {
            context.Cancel = true;
            stop.TrySetResult();
        });
        AppDomain.CurrentDomain.ProcessExit += (_, _) => stop.TrySetResult();

        await stop.Task;
        return 0;
    }

    private static DownloadClientTypeName ReadClient()
    {
        string? raw = Environment.GetEnvironmentVariable("STRESS_CLIENT");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return DownloadClientTypeName.qBittorrent;
        }

        if (!Enum.TryParse(raw.Trim(), ignoreCase: true, out DownloadClientTypeName client)
            || client is DownloadClientTypeName.Unknown
            || !Enum.IsDefined(client))
        {
            throw new ArgumentException($"unknown download client '{raw}'. Expected qbittorrent, transmission, deluge, utorrent, rtorrent, sabnzbd or amule.");
        }

        return client;
    }

    private static int ReadInt(string name, int fallback)
    {
        string? raw = Environment.GetEnvironmentVariable(name);
        return int.TryParse(raw, out int value) ? value : fallback;
    }

    private static int? ReadNullableInt(string name)
    {
        string? raw = Environment.GetEnvironmentVariable(name);
        return int.TryParse(raw, out int value) ? value : null;
    }

    private static double ReadDouble(string name, double fallback)
    {
        string? raw = Environment.GetEnvironmentVariable(name);
        return double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double value)
            ? value
            : fallback;
    }
}
