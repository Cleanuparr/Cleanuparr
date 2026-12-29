using Cleanuparr.Domain.Enums;

namespace Cleanuparr.StressTests.Files;

public sealed record FilesOptions(
    FilesLayout Layout,
    DownloadClientTypeName Client,
    string Root,
    int Seed,
    int TorrentCount,
    int FilesPerTorrent,
    double BlockedFileShare,
    int DiskEntries,
    int ClientIndex,
    int ClientCount,
    int Puid,
    int Pgid,
    int Items,
    int EpisodesPerSeries)
{
    public static FilesOptions Parse(string[] args)
    {
        Dictionary<string, string> map = new(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
            {
                continue;
            }

            map[arg] = args[++i];
        }

        string layoutValue = map.GetValueOrDefault("--layout", "orphaned");
        FilesLayout layout = layoutValue.Trim().ToLowerInvariant() switch
        {
            "orphaned" => FilesLayout.Orphaned,
            "hardlinks" => FilesLayout.Hardlinks,
            _ => throw new ArgumentException($"unknown files layout '{layoutValue}'"),
        };

        return new FilesOptions(
            layout,
            ParseClient(map.GetValueOrDefault("--client", "qbittorrent")),
            map.GetValueOrDefault("--root", "/data"),
            ParseInt(map, "--seed", 42),
            ParseInt(map, "--torrents", 100),
            ParseInt(map, "--files-per-torrent", 4),
            ParseDouble(map, "--blocked-file-share", 0.25),
            ParseInt(map, "--disk-entries", 1000),
            ParseInt(map, "--client-index", 0),
            ParseInt(map, "--client-count", 1),
            ParseInt(map, "--puid", 1000),
            ParseInt(map, "--pgid", 1000),
            ParseInt(map, "--items", 1000),
            ParseInt(map, "--episodes-per-series", 20));
    }

    private static DownloadClientTypeName ParseClient(string raw)
    {
        if (Enum.TryParse(raw.Trim(), ignoreCase: true, out DownloadClientTypeName client)
            && client is not DownloadClientTypeName.Unknown
            && Enum.IsDefined(client))
        {
            return client;
        }

        throw new ArgumentException($"unknown download client '{raw}'");
    }

    private static int ParseInt(Dictionary<string, string> map, string key, int fallback)
    {
        string? raw = map.GetValueOrDefault(key);
        return int.TryParse(raw, out int value) ? value : fallback;
    }

    private static double ParseDouble(Dictionary<string, string> map, string key, double fallback)
    {
        string? raw = map.GetValueOrDefault(key);
        return double.TryParse(
            raw,
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out double value)
            ? value
            : fallback;
    }
}
