using System.Globalization;
using System.Text.Json;
using Cleanuparr.StressTests.Generators;

namespace Cleanuparr.StressTests.Mock;

/// <summary>
/// SABnzbd HTTP API endpoints served by the same Kestrel host as the arr mock.
/// Every mutation is acknowledged without changing the queue or history.
/// </summary>
public sealed class MockSabnzbdEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly MockClientSource _source;
    private readonly Lazy<List<Dictionary<string, object?>>> _queueSlots;
    private readonly Lazy<List<Dictionary<string, object?>>> _historySlots;

    public MockSabnzbdEndpoints(TorrentDataGenerator generator)
    {
        _source = new MockClientSource(generator);
        _queueSlots = new Lazy<List<Dictionary<string, object?>>>(() =>
            _source.Torrents.Where(torrent => !torrent.IsCompleted).Select(BuildQueueSlot).ToList());
        _historySlots = new Lazy<List<Dictionary<string, object?>>>(() =>
            _source.Torrents.Where(torrent => torrent.IsCompleted).Select(BuildHistorySlot).ToList());
    }

    public void Map(WebApplication app)
    {
        app.MapGet("/api", (HttpContext ctx) =>
        {
            string mode = ctx.Request.Query["mode"].ToString();
            string apiKey = ctx.Request.Query["apikey"].ToString();

            if (!string.Equals(mode, "version", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(apiKey))
            {
                return Results.Text("API Key Incorrect", "text/plain", statusCode: 403);
            }

            return mode.ToLowerInvariant() switch
            {
                "version" => Results.Text("{\"version\":\"4.3.1\"}", "application/json"),
                "get_config" => Results.Text(
                    "{\"config\":{\"misc\":{\"download_dir\":\"/downloads/incomplete\",\"complete_dir\":\"/downloads/complete\"}}}",
                    "application/json"),
                "queue" => HandleQueue(ctx),
                "history" => HandleHistory(ctx),
                _ => Results.Text("{\"status\":true}", "application/json"),
            };
        });
    }

    private IResult HandleQueue(HttpContext ctx)
    {
        if (!string.IsNullOrEmpty(ctx.Request.Query["name"].ToString()))
        {
            return Results.Text("{\"status\":true}", "application/json");
        }

        string? nzoFilter = ctx.Request.Query["nzo_ids"].ToString();
        if (!string.IsNullOrWhiteSpace(nzoFilter))
        {
            List<Dictionary<string, object?>> filtered = [];
            foreach (string id in nzoFilter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                TorrentData? torrent = _source.Find(id);
                if (torrent is not null && !torrent.IsCompleted)
                {
                    filtered.Add(BuildQueueSlot(torrent));
                }
            }

            return Results.Bytes(SerializeQueue(filtered), "application/json");
        }

        int? limit = ReadLimit(ctx);
        if (limit is not null && limit.Value > 0)
        {
            return Results.Bytes(SerializeQueue(_queueSlots.Value.Take(limit.Value).ToList()), "application/json");
        }

        byte[] body = _source.Cached("queue", () => SerializeQueue(_queueSlots.Value));
        return Results.Bytes(body, "application/json");
    }

    private IResult HandleHistory(HttpContext ctx)
    {
        if (!string.IsNullOrEmpty(ctx.Request.Query["name"].ToString()))
        {
            return Results.Text("{\"status\":true}", "application/json");
        }

        string? nzoFilter = ctx.Request.Query["nzo_ids"].ToString();
        if (!string.IsNullOrWhiteSpace(nzoFilter))
        {
            List<Dictionary<string, object?>> filtered = [];
            foreach (string id in nzoFilter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                TorrentData? torrent = _source.Find(id);
                if (torrent is not null && torrent.IsCompleted)
                {
                    filtered.Add(BuildHistorySlot(torrent));
                }
            }

            return Results.Bytes(SerializeHistory(filtered), "application/json");
        }

        int? limit = ReadLimit(ctx);
        if (limit is not null && limit.Value > 0)
        {
            return Results.Bytes(SerializeHistory(_historySlots.Value.Take(limit.Value).ToList()), "application/json");
        }

        byte[] body = _source.Cached("history", () => SerializeHistory(_historySlots.Value));
        return Results.Bytes(body, "application/json");
    }

    private static Dictionary<string, object?> BuildQueueSlot(TorrentData torrent)
    {
        double totalMb = torrent.TotalSize / (1024.0 * 1024.0);
        double leftMb = (torrent.TotalSize - torrent.Downloaded) / (1024.0 * 1024.0);
        double progressPercent = torrent.Progress * 100.0;

        return new Dictionary<string, object?>
        {
            ["status"] = "Downloading",
            ["index"] = (int)torrent.Index,
            ["eta"] = "0:00:00",
            ["missing"] = 0,
            ["avail"] = 100,
            ["nzo_id"] = torrent.Hash,
            ["unpackopts"] = "3",
            ["priority"] = "Normal",
            ["script"] = "None",
            ["filename"] = torrent.Name,
            ["cat"] = torrent.Category,
            ["size"] = FormatMegabytes(totalMb),
            ["sizeleft"] = FormatMegabytes(leftMb),
            ["percentage"] = progressPercent.ToString("0", CultureInfo.InvariantCulture),
            ["mb"] = totalMb.ToString("0.00", CultureInfo.InvariantCulture),
            ["mbleft"] = leftMb.ToString("0.00", CultureInfo.InvariantCulture),
            ["timeleft"] = "0:00:00",
        };
    }

    private static Dictionary<string, object?> BuildHistorySlot(TorrentData torrent)
    {
        return new Dictionary<string, object?>
        {
            ["nzo_id"] = torrent.Hash,
            ["name"] = torrent.Name,
            ["status"] = "Completed",
            ["storage"] = $"/downloads/complete/{torrent.Name}",
            ["fail_message"] = string.Empty,
            ["bytes"] = torrent.TotalSize,
            ["category"] = torrent.Category,
            ["completed"] = torrent.CompletedOn?.ToUnixTimeSeconds() ?? 0,
        };
    }

    private static byte[] SerializeQueue(List<Dictionary<string, object?>> slots)
    {
        Dictionary<string, object?> queue = new()
        {
            ["status"] = "Downloading",
            ["speed"] = "0.00 KB/s",
            ["speedlimit"] = "100 %",
            ["speedlimit_abs"] = "0",
            ["paused"] = false,
            ["noofslots"] = slots.Count,
            ["limit"] = 0,
            ["start"] = 0,
            ["finish"] = slots.Count,
            ["cache_art"] = 0,
            ["cache_size"] = 0,
            ["kbpersec"] = "0.00",
            ["timeleft"] = "0:00:00",
            ["eta"] = "unknown",
            ["slots"] = slots,
        };

        return JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?> { ["queue"] = queue }, JsonOptions);
    }

    private static byte[] SerializeHistory(List<Dictionary<string, object?>> slots)
    {
        Dictionary<string, object?> history = new()
        {
            ["noofslots"] = slots.Count,
            ["limit"] = 0,
            ["start"] = 0,
            ["finish"] = slots.Count,
            ["slots"] = slots,
        };

        return JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?> { ["history"] = history }, JsonOptions);
    }

    private static int? ReadLimit(HttpContext ctx)
    {
        string raw = ctx.Request.Query["limit"].ToString();
        return int.TryParse(raw, out int value) ? value : null;
    }

    private static string FormatMegabytes(double megabytes)
    {
        return megabytes >= 1024.0
            ? $"{megabytes / 1024.0:0.0} GB"
            : $"{megabytes:0.0} MB";
    }
}
