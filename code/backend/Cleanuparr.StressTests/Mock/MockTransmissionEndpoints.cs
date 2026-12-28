using System.Globalization;
using System.Text.Json;
using Cleanuparr.StressTests.Generators;

namespace Cleanuparr.StressTests.Mock;

/// <summary>
/// Transmission JSON-RPC endpoints served by the same Kestrel host as the arr mock.
/// Every mutation is acknowledged without changing the torrent list.
/// </summary>
public sealed class MockTransmissionEndpoints
{
    private const string SessionId = "stress-transmission-session";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly string[] AllFields =
    [
        "activityDate",
        "addedDate",
        "availability",
        "comment",
        "creator",
        "dateCreated",
        "doneDate",
        "downloadDir",
        "downloadedEver",
        "downloadLimit",
        "downloadLimited",
        "error",
        "errorString",
        "eta",
        "etaIdle",
        "file-count",
        "files",
        "fileStats",
        "hashString",
        "id",
        "isFinished",
        "isPrivate",
        "isStalled",
        "labels",
        "leftUntilDone",
        "magnetLink",
        "name",
        "peersConnected",
        "percentComplete",
        "percentDone",
        "queuePosition",
        "rateDownload",
        "rateUpload",
        "secondsSeeding",
        "seedIdleLimit",
        "seedIdleMode",
        "seedRatioLimit",
        "seedRatioMode",
        "sequentialDownload",
        "sizeWhenDone",
        "startDate",
        "status",
        "totalSize",
        "trackerStats",
        "trackers",
        "uploadedEver",
        "uploadLimit",
        "uploadLimited",
        "uploadRatio",
    ];

    private static readonly string SessionArgumentsJson = """
        {"alt-speed-down":50,"alt-speed-enabled":false,"alt-speed-time-begin":540,"alt-speed-time-day":127,"alt-speed-time-enabled":false,"alt-speed-time-end":1020,"alt-speed-up":50,"anti-brute-force-enabled":false,"anti-brute-force-threshold":100,"blocklist-enabled":false,"blocklist-size":0,"blocklist-url":"http://www.example.com/blocklist","cache-size-mb":4,"config-dir":"/config","default-trackers":"","dht-enabled":true,"download-dir":"/downloads/complete","download-dir-free-space":-1,"download-queue-enabled":true,"download-queue-size":5,"encryption":"preferred","idle-seeding-limit":30,"idle-seeding-limit-enabled":false,"incomplete-dir":"/downloads/incomplete","incomplete-dir-enabled":true,"lpd-enabled":false,"peer-limit-global":200,"peer-limit-per-torrent":50,"peer-port":51413,"peer-port-random-on-start":false,"pex-enabled":true,"port-forwarding-enabled":true,"queue-stalled-enabled":true,"queue-stalled-minutes":30,"rename-partial-files":true,"rpc-version":17,"rpc-version-minimum":14,"rpc-version-semver":"5.3.0","script-torrent-added-enabled":false,"script-torrent-added-filename":"","script-torrent-done-enabled":false,"script-torrent-done-filename":"","script-torrent-done-seeding-enabled":false,"script-torrent-done-seeding-filename":"","seed-queue-enabled":false,"seed-queue-size":10,"seedRatioLimit":2,"seedRatioLimited":false,"session-id":"sDkD8Vip3NY4sUBBZOxStYxZ67enTxmXoTTlNMveSK13vPfS","speed-limit-down":100,"speed-limit-down-enabled":false,"speed-limit-up":100,"speed-limit-up-enabled":false,"start-added-torrents":true,"tcp-enabled":true,"trash-original-torrent-files":false,"units":{"memory-bytes":1024,"memory-units":["KiB","MiB","GiB","TiB"],"size-bytes":1000,"size-units":["kB","MB","GB","TB"],"speed-bytes":1000,"speed-units":["kB/s","MB/s","GB/s","TB/s"]},"utp-enabled":false,"version":"4.0.6 (38c164933e)"}
        """;

    private readonly MockClientSource _source;

    public MockTransmissionEndpoints(TorrentDataGenerator generator)
    {
        _source = new MockClientSource(generator);
    }

    public void Map(WebApplication app)
    {
        app.MapPost("/rpc", async (HttpContext ctx) =>
        {
            if (!ctx.Request.Headers.TryGetValue("X-Transmission-Session-Id", out Microsoft.Extensions.Primitives.StringValues sessionId)
                || !string.Equals(sessionId.ToString(), SessionId, StringComparison.Ordinal))
            {
                ctx.Response.StatusCode = 409;
                ctx.Response.Headers["X-Transmission-Session-Id"] = SessionId;
                return;
            }

            JsonDocument document;
            try
            {
                document = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
            }
            catch (JsonException)
            {
                ctx.Response.StatusCode = 400;
                return;
            }

            using (document)
            {
                JsonElement root = document.RootElement;
                string method = root.TryGetProperty("method", out JsonElement methodElement)
                    ? methodElement.GetString() ?? string.Empty
                    : string.Empty;
                long? tag = root.TryGetProperty("tag", out JsonElement tagElement) && tagElement.TryGetInt64(out long parsedTag)
                    ? parsedTag
                    : null;
                JsonElement arguments = root.TryGetProperty("arguments", out JsonElement argumentsElement)
                    ? argumentsElement
                    : default;

                string tagSuffix = tag is null
                    ? string.Empty
                    : ",\"tag\":" + tag.Value.ToString(CultureInfo.InvariantCulture);

                if (method == "session-get")
                {
                    ctx.Response.ContentType = "application/json";
                    await ctx.Response.WriteAsync(
                        $"{{\"arguments\":{SessionArgumentsJson},\"result\":\"success\"{tagSuffix}}}",
                        ctx.RequestAborted);
                    return;
                }

                if (method == "torrent-get")
                {
                    await WriteTorrentGetAsync(ctx, arguments, tagSuffix);
                    return;
                }

                ctx.Response.ContentType = "application/json";
                await ctx.Response.WriteAsync(
                    $"{{\"arguments\":{{}},\"result\":\"success\"{tagSuffix}}}",
                    ctx.RequestAborted);
            }
        });
    }

    private async Task WriteTorrentGetAsync(HttpContext ctx, JsonElement arguments, string tagSuffix)
    {
        string[] requestedFields = ReadFields(arguments);
        HashSet<string> requestedSet = new(requestedFields, StringComparer.Ordinal);
        string[] orderedFields = requestedFields.Length == 0
            ? AllFields
            : AllFields.Where(requestedSet.Contains).ToArray();

        List<TorrentData> selected = SelectTorrents(arguments);

        string fieldsKey = string.Join(",", orderedFields);
        byte[] body = _source.Cached($"torrents:{fieldsKey}", () =>
        {
            List<Dictionary<string, object?>> rows = new(_source.Torrents.Count);
            foreach (TorrentData torrent in _source.Torrents)
            {
                rows.Add(BuildTorrent(torrent, orderedFields));
            }

            return JsonSerializer.SerializeToUtf8Bytes(rows, JsonOptions);
        });

        if (selected.Count != _source.Torrents.Count)
        {
            List<Dictionary<string, object?>> rows = new(selected.Count);
            foreach (TorrentData torrent in selected)
            {
                rows.Add(BuildTorrent(torrent, orderedFields));
            }

            body = JsonSerializer.SerializeToUtf8Bytes(rows, JsonOptions);
        }

        string prefix = "{\"arguments\":{\"torrents\":";
        string suffix = $",\"removed\":[]}},\"result\":\"success\"{tagSuffix}}}";
        await MockResponseWriter.WriteJsonAsync(ctx, prefix, body, suffix);
    }

    private List<TorrentData> SelectTorrents(JsonElement arguments)
    {
        if (arguments.ValueKind is not JsonValueKind.Object
            || !arguments.TryGetProperty("ids", out JsonElement ids)
            || ids.ValueKind is JsonValueKind.Undefined
            || ids.ValueKind is JsonValueKind.Null)
        {
            return _source.Torrents.ToList();
        }

        if (ids.ValueKind is JsonValueKind.String)
        {
            string value = ids.GetString() ?? string.Empty;
            return string.Equals(value, "recently-active", StringComparison.OrdinalIgnoreCase)
                ? _source.Torrents.ToList()
                : MatchId(value);
        }

        if (ids.ValueKind is not JsonValueKind.Array)
        {
            return _source.Torrents.ToList();
        }

        List<TorrentData> matched = [];
        foreach (JsonElement id in ids.EnumerateArray())
        {
            if (id.ValueKind is JsonValueKind.Number && id.TryGetInt64(out long numericId))
            {
                long index = numericId - 1;
                if (index >= 0 && index < _source.Torrents.Count)
                {
                    matched.Add(_source.Torrents[(int)index]);
                }
            }
            else if (id.ValueKind is JsonValueKind.String)
            {
                string value = id.GetString() ?? string.Empty;
                if (long.TryParse(value, out long parsed))
                {
                    long index = parsed - 1;
                    if (index >= 0 && index < _source.Torrents.Count)
                    {
                        matched.Add(_source.Torrents[(int)index]);
                    }
                }
                else
                {
                    TorrentData? torrent = _source.Find(value);
                    if (torrent is not null)
                    {
                        matched.Add(torrent);
                    }
                }
            }
        }

        return matched;
    }

    private List<TorrentData> MatchId(string id)
    {
        List<TorrentData> matched = [];
        if (long.TryParse(id, out long parsed))
        {
            long index = parsed - 1;
            if (index >= 0 && index < _source.Torrents.Count)
            {
                matched.Add(_source.Torrents[(int)index]);
            }

            return matched;
        }

        TorrentData? torrent = _source.Find(id);
        if (torrent is not null)
        {
            matched.Add(torrent);
        }

        return matched;
    }

    private static string[] ReadFields(JsonElement arguments)
    {
        if (arguments.ValueKind is not JsonValueKind.Object
            || !arguments.TryGetProperty("fields", out JsonElement fields)
            || fields.ValueKind is not JsonValueKind.Array)
        {
            return [];
        }

        List<string> result = [];
        foreach (JsonElement field in fields.EnumerateArray())
        {
            if (field.ValueKind is JsonValueKind.String)
            {
                string? name = field.GetString();
                if (!string.IsNullOrEmpty(name))
                {
                    result.Add(name);
                }
            }
        }

        return result.ToArray();
    }

    private Dictionary<string, object?> BuildTorrent(TorrentData torrent, string[] fields)
    {
        Dictionary<string, object?> result = new(fields.Length);
        foreach (string field in fields)
        {
            result[field] = GetFieldValue(torrent, field);
        }

        return result;
    }

    private object? GetFieldValue(TorrentData torrent, string field)
    {
        long addedAt = torrent.AddedOn.ToUnixTimeSeconds();
        long completedAt = torrent.CompletedOn?.ToUnixTimeSeconds() ?? 0;

        return field switch
        {
            "activityDate" => torrent.LastActivity.ToUnixTimeSeconds(),
            "addedDate" => addedAt,
            "availability" => new[] { 1, 0 },
            "comment" => string.Empty,
            "creator" => string.Empty,
            "dateCreated" => addedAt,
            "doneDate" => torrent.IsCompleted ? completedAt : 0,
            "downloadDir" => $"{torrent.SavePath}/{torrent.Category}",
            "downloadedEver" => torrent.Downloaded,
            "downloadLimit" => -1,
            "downloadLimited" => false,
            "error" => 0,
            "errorString" => string.Empty,
            "eta" => torrent.IsCompleted ? -1 : torrent.EtaSeconds,
            "etaIdle" => -1,
            "file-count" => -1,
            "files" => BuildFiles(torrent),
            "fileStats" => BuildFileStats(torrent),
            "hashString" => torrent.Hash,
            "id" => torrent.Index + 1,
            "isFinished" => torrent.IsCompleted,
            "isPrivate" => torrent.IsPrivate,
            "isStalled" => torrent.Profile is TorrentLoadProfile.StalledDownloading,
            "labels" => torrent.Tags.ToArray(),
            "leftUntilDone" => torrent.TotalSize - torrent.Downloaded,
            "magnetLink" => $"magnet:?xt=urn:btih:{torrent.Hash}",
            "name" => torrent.Name,
            "peersConnected" => 1,
            "percentComplete" => torrent.Progress * 100.0,
            "percentDone" => torrent.Progress,
            "queuePosition" => torrent.Index,
            "rateDownload" => torrent.DownloadSpeed,
            "rateUpload" => 0,
            "secondsSeeding" => torrent.SeedingTimeSeconds,
            "seedIdleLimit" => 30,
            "seedIdleMode" => 0,
            "seedRatioLimit" => 2,
            "seedRatioMode" => 0,
            "sequentialDownload" => false,
            "sizeWhenDone" => torrent.TotalSize,
            "startDate" => addedAt,
            "status" => torrent.IsCompleted ? 6 : 4,
            "totalSize" => torrent.TotalSize,
            "trackerStats" => BuildTrackerStats(torrent),
            "trackers" => BuildTrackers(torrent),
            "uploadedEver" => (long)Math.Round(torrent.TotalSize * torrent.Ratio),
            "uploadLimit" => -1,
            "uploadLimited" => false,
            "uploadRatio" => torrent.Ratio,
            _ => null,
        };
    }

    private List<Dictionary<string, object?>> BuildFiles(TorrentData torrent)
    {
        List<Dictionary<string, object?>> files = new();
        foreach (TorrentFileData file in _source.Files(torrent.Index))
        {
            files.Add(new Dictionary<string, object?>
            {
                ["bytesCompleted"] = (long)Math.Round(file.Size * torrent.Progress),
                ["length"] = file.Size,
                ["name"] = file.Name,
                ["beginPiece"] = 0,
                ["endPiece"] = 0,
            });
        }

        return files;
    }

    private List<Dictionary<string, object?>> BuildFileStats(TorrentData torrent)
    {
        List<Dictionary<string, object?>> stats = new();
        foreach (TorrentFileData file in _source.Files(torrent.Index))
        {
            stats.Add(new Dictionary<string, object?>
            {
                ["bytesCompleted"] = (long)Math.Round(file.Size * torrent.Progress),
                ["priority"] = 1,
                ["wanted"] = true,
            });
        }

        return stats;
    }

    private static List<Dictionary<string, object?>> BuildTrackers(TorrentData torrent)
    {
        return
        [
            new Dictionary<string, object?>
            {
                ["announce"] = torrent.TrackerUrl,
                ["id"] = 0,
                ["scrape"] = string.Empty,
                ["sitename"] = torrent.TrackerDomain,
                ["tier"] = 0,
            },
        ];
    }

    private static List<Dictionary<string, object?>> BuildTrackerStats(TorrentData torrent)
    {
        long now = torrent.LastActivity.ToUnixTimeSeconds();
        return
        [
            new Dictionary<string, object?>
            {
                ["announce"] = torrent.TrackerUrl,
                ["announceState"] = 1,
                ["downloadCount"] = -1,
                ["hasAnnounced"] = true,
                ["hasScraped"] = false,
                ["host"] = torrent.TrackerDomain,
                ["id"] = 0,
                ["isBackup"] = false,
                ["lastAnnouncePeerCount"] = 1,
                ["lastAnnounceResult"] = "Success",
                ["lastAnnounceStartTime"] = now,
                ["lastAnnounceSucceeded"] = true,
                ["lastAnnounceTime"] = now,
                ["lastAnnounceTimedOut"] = false,
                ["lastScrapeResult"] = string.Empty,
                ["lastScrapeStartTime"] = 0,
                ["lastScrapeSucceeded"] = false,
                ["lastScrapeTime"] = 0,
                ["lastScrapeTimedOut"] = false,
                ["leecherCount"] = 0,
                ["nextAnnounceTime"] = now + 1800,
                ["nextScrapeTime"] = 0,
                ["scrape"] = string.Empty,
                ["scrapeState"] = 0,
                ["seederCount"] = 1,
                ["sitename"] = torrent.TrackerDomain,
                ["tier"] = 0,
            },
        ];
    }
}
