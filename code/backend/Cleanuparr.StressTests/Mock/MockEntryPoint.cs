using System.Runtime.InteropServices;
using Cleanuparr.StressTests.Generators;

namespace Cleanuparr.StressTests.Mock;

public static class MockEntryPoint
{
    public static async Task<int> RunAsync(string[] args)
    {
        int port = ReadInt("STRESS_MOCK_PORT", 9100);
        int seed = ReadInt("STRESS_SEED", 42);
        int series = ReadInt("STRESS_ITEMS_SERIES", ReadInt("STRESS_SERIES", 1000));
        int movies = ReadInt("STRESS_ITEMS_MOVIES", ReadInt("STRESS_MOVIES", 1000));
        int episodesPerSeries = ReadInt("STRESS_ITEMS_EPISODES", ReadInt("STRESS_EPISODES_PER_SERIES", 20));
        int queueSize = ReadInt("STRESS_ITEMS_QUEUE", 100);

        SonarrDataGenerator sonarr = new(seed, series);
        RadarrDataGenerator radarr = new(seed, movies);
        EpisodeDataGenerator episodes = new(seed, episodesPerSeries, series);
        QueueDataGenerator sonarrQueue = new(seed, queueSize, isSonarr: true, series, episodesPerSeries);
        QueueDataGenerator radarrQueue = new(seed, queueSize, isSonarr: false, movies, episodesPerSeries);

        await using MockArrServer server = await MockArrServer.StartAsync(sonarr, radarr, episodes, sonarrQueue, radarrQueue, port);

        Console.WriteLine($"mock-arr listening on :{port} (series={series}, movies={movies}, eps/series={episodesPerSeries}, queue={queueSize}, seed={seed})");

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

    private static int ReadInt(string name, int fallback)
    {
        string? raw = Environment.GetEnvironmentVariable(name);
        return int.TryParse(raw, out int value) ? value : fallback;
    }
}
