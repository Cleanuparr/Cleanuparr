using System.Text.Json;
using Cleanuparr.StressTests.Generators;

namespace Cleanuparr.StressTests.Mock;

/// <summary>
/// uTorrent Web UI endpoints served by the same Kestrel host as the arr mock.
/// Every mutation is acknowledged without changing the torrent list.
/// </summary>
public sealed class MockUTorrentEndpoints
{
    private const int StartedCheckedLoaded = 137;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly MockClientSource _source;

    public MockUTorrentEndpoints(TorrentDataGenerator generator)
    {
        _source = new MockClientSource(generator);
    }

    public void Map(WebApplication app)
    {
        app.MapGet("/gui/token.html", (HttpContext ctx) =>
        {
            ctx.Response.Cookies.Append("GUID", "stress-guid");
            return Results.Text("<html><div id='token' style='display:none;'>stress-token</div></html>", "text/html");
        });

        app.MapGet("/gui/", (HttpContext ctx) =>
        {
            string action = ctx.Request.Query["action"].ToString();
            if (string.IsNullOrEmpty(action) && !ctx.Request.Query.ContainsKey("list"))
            {
                return Results.Text("{\"build\":45816}", "application/json");
            }

            if (string.IsNullOrEmpty(action))
            {
                byte[] body = _source.Cached("list", BuildList);
                return Results.Bytes(body, "application/json");
            }

            string hash = ctx.Request.Query["hash"].ToString();
            switch (action)
            {
                case "getfiles":
                    return Results.Bytes(GetFilesBody(hash), "application/json");
                case "getprops":
                    return Results.Bytes(GetPropsBody(hash), "application/json");
                default:
                    return Results.Text("{}", "application/json");
            }
        });
    }

    private byte[] BuildList()
    {
        List<object?[]> rows = new(_source.Torrents.Count);
        foreach (TorrentData torrent in _source.Torrents)
        {
            rows.Add(BuildTorrentRow(torrent));
        }

        List<object?[]> labels =
        [
            new object?[] { "stress-cat-0", 0 },
            new object?[] { "stress-cat-1", 0 },
            new object?[] { "stress-cat-2", 0 },
        ];

        Dictionary<string, object?> response = new()
        {
            ["build"] = 45816,
            ["torrents"] = rows,
            ["label"] = labels,
        };
        return JsonSerializer.SerializeToUtf8Bytes(response, JsonOptions);
    }

    private byte[] GetFilesBody(string hash)
    {
        TorrentData? torrent = _source.Find(hash);
        if (torrent is null)
        {
            Dictionary<string, object?> missing = new()
            {
                ["build"] = 45816,
                ["files"] = new object?[] { hash, Array.Empty<object?[]>() },
            };
            return JsonSerializer.SerializeToUtf8Bytes(missing, JsonOptions);
        }

        byte[] body = _source.Cached($"files:{torrent.Index}", () =>
        {
            List<object?[]> rows = new();
            foreach (TorrentFileData file in _source.Files(torrent.Index))
            {
                rows.Add(
                [
                    file.Name,
                    file.Size,
                    (long)Math.Round(file.Size * torrent.Progress),
                    2,
                ]);
            }

            Dictionary<string, object?> response = new()
            {
                ["build"] = 45816,
                ["files"] = new object?[] { torrent.Hash, rows },
            };
            return JsonSerializer.SerializeToUtf8Bytes(response, JsonOptions);
        });

        return body;
    }

    private byte[] GetPropsBody(string hash)
    {
        TorrentData? torrent = _source.Find(hash);
        if (torrent is null)
        {
            return JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?> { ["props"] = Array.Empty<object>() }, JsonOptions);
        }

        byte[] body = _source.Cached($"props:{torrent.Index}", () =>
        {
            Dictionary<string, object?> props = new()
            {
                ["hash"] = torrent.Hash,
                ["trackers"] = torrent.TrackerUrl + "\r\n",
                ["uploadlimit"] = -1,
                ["downloadlimit"] = -1,
                ["superseed"] = 0,
                ["dht"] = 1,
                ["pex"] = 1,
                ["seedoverride"] = 0,
                ["seedratio"] = 0,
                ["seedtime"] = 0,
                ["uploadslots"] = 1,
            };
            return JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?> { ["props"] = new[] { props } }, JsonOptions);
        });

        return body;
    }

    private static object?[] BuildTorrentRow(TorrentData torrent)
    {
        int progress = (int)Math.Round(torrent.Progress * 1000.0);
        int ratioRaw = (int)Math.Round(torrent.Ratio * 1000.0);
        long uploaded = torrent.IsCompleted ? (long)Math.Round(torrent.TotalSize * torrent.Ratio) : 0;

        return
        [
            torrent.Hash,
            StartedCheckedLoaded,
            torrent.Name,
            torrent.TotalSize,
            progress,
            torrent.Downloaded,
            uploaded,
            ratioRaw,
            0,
            torrent.DownloadSpeed,
            (int)torrent.EtaSeconds,
            torrent.Category,
            1,
            1,
            1,
            1,
            1,
            (int)torrent.Index,
            torrent.TotalSize - torrent.Downloaded,
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            torrent.AddedOn.ToUnixTimeSeconds(),
            torrent.IsCompleted ? torrent.CompletedOn?.ToUnixTimeSeconds() ?? 0 : 0,
            string.Empty,
            torrent.SavePath,
        ];
    }
}
