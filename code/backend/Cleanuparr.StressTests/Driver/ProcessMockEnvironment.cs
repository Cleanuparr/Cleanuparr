using System.Globalization;

namespace Cleanuparr.StressTests.Driver;

public static class ProcessMockEnvironment
{
    public static Dictionary<string, string?> Build(DriverOptions options, int mockPort)
    {
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["STRESS_MOCK_PORT"] = mockPort.ToString(CultureInfo.InvariantCulture),
            ["STRESS_CLIENT"] = options.Client.ToString(),
            ["STRESS_SEED"] = options.Seed.ToString(CultureInfo.InvariantCulture),
            ["STRESS_ARR_INSTANCES"] = options.ArrInstances.ToString(CultureInfo.InvariantCulture),
            ["STRESS_CLIENT_INSTANCES"] = options.ClientInstances.ToString(CultureInfo.InvariantCulture),
            ["STRESS_BLOCKLIST_PATTERNS"] = options.BlocklistPatterns.ToString(CultureInfo.InvariantCulture),
            ["STRESS_ITEMS_TORRENTS"] = options.TorrentCount.ToString(CultureInfo.InvariantCulture),
            ["STRESS_ITEMS_TORRENT_FILES"] = options.TorrentFiles.ToString(CultureInfo.InvariantCulture),
            ["STRESS_ITEMS_SERIES"] = options.Series.ToString(CultureInfo.InvariantCulture),
            ["STRESS_ITEMS_MOVIES"] = options.Movies.ToString(CultureInfo.InvariantCulture),
            ["STRESS_ITEMS_EPISODES"] = options.EpisodesPerSeries.ToString(CultureInfo.InvariantCulture),
            ["STRESS_ITEMS_QUEUE"] = options.QueueItems.ToString(CultureInfo.InvariantCulture),
            ["STRESS_BLOCKED_FILE_SHARE"] = options.BlockedFileShare.ToString(CultureInfo.InvariantCulture),
            ["STRESS_MUTATE_MOCK"] = options.MutateMock ? "1" : null,
        };
    }
}
