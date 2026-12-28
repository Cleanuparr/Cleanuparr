using System.Globalization;
using System.Text.Json;
using Cleanuparr.StressTests.Generators;

namespace Cleanuparr.StressTests.Mock;

/// <summary>
/// Deluge Web UI JSON-RPC endpoints served by the same Kestrel host as the arr mock.
/// Every mutation is acknowledged without changing the torrent list.
/// </summary>
public sealed class MockDelugeEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly string[] AllFields =
    [
        "hash",
        "state",
        "name",
        "eta",
        "private",
        "total_done",
        "is_finished",
        "label",
        "seeding_time",
        "ratio",
        "total_seeds",
        "trackers",
        "download_payload_rate",
        "total_size",
        "download_location",
    ];

    private readonly MockClientSource _source;

    public MockDelugeEndpoints(TorrentDataGenerator generator)
    {
        _source = new MockClientSource(generator);
    }

    public void Map(WebApplication app)
    {
        app.MapPost("/json", async (HttpContext ctx) =>
        {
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
                int id = root.TryGetProperty("id", out JsonElement idElement) && idElement.TryGetInt32(out int parsedId)
                    ? parsedId
                    : 0;
                string method = root.TryGetProperty("method", out JsonElement methodElement)
                    ? methodElement.GetString() ?? string.Empty
                    : string.Empty;
                JsonElement parameters = root.TryGetProperty("params", out JsonElement paramsElement)
                    ? paramsElement
                    : default;

                switch (method)
                {
                    case "auth.login":
                        ctx.Response.Cookies.Append("_session_id", "stress");
                        await WriteResultAsync(ctx, id, JsonSerializer.SerializeToUtf8Bytes(true, JsonOptions));
                        return;
                    case "auth.delete_session":
                    case "web.connected":
                        await WriteResultAsync(ctx, id, JsonSerializer.SerializeToUtf8Bytes(true, JsonOptions));
                        return;
                    case "web.get_hosts":
                        await WriteResultAsync(
                            ctx,
                            id,
                            JsonSerializer.SerializeToUtf8Bytes(
                                new object?[][] { new object?[] { "stress-host", "127.0.0.1", 58846, "localclient" } },
                                JsonOptions));
                        return;
                    case "web.connect":
                        await WriteResultAsync(ctx, id, JsonSerializer.SerializeToUtf8Bytes(new[] { "stress-host" }, JsonOptions));
                        return;
                    case "label.get_labels":
                        await WriteResultAsync(
                            ctx,
                            id,
                            JsonSerializer.SerializeToUtf8Bytes(new[] { "stress-cat-0", "stress-cat-1", "stress-cat-2" }, JsonOptions));
                        return;
                    case "label.add":
                    case "label.set_torrent":
                    case "core.set_torrent_options":
                        await WriteResultAsync(ctx, id, JsonSerializer.SerializeToUtf8Bytes<object?>(null, JsonOptions));
                        return;
                    case "core.remove_torrents":
                    case "core.pause_torrents":
                    case "core.resume_torrents":
                        await WriteResultAsync(ctx, id, JsonSerializer.SerializeToUtf8Bytes(Array.Empty<object>(), JsonOptions));
                        return;
                    case "core.get_torrents_status":
                        await HandleTorrentsStatusAsync(ctx, id, parameters);
                        return;
                    case "web.get_torrent_status":
                        await HandleTorrentStatusAsync(ctx, id, parameters);
                        return;
                    case "web.get_torrent_files":
                        await HandleTorrentFilesAsync(ctx, id, parameters);
                        return;
                    default:
                        await WriteResultAsync(ctx, id, JsonSerializer.SerializeToUtf8Bytes<object?>(null, JsonOptions));
                        return;
                }
            }
        });
    }

    private async Task HandleTorrentsStatusAsync(HttpContext ctx, int id, JsonElement parameters)
    {
        HashSet<string>? filter = ReadFilter(parameters);
        string[] fields = ReadFields(parameters, 1) ?? AllFields;

        if (filter is null)
        {
            string fieldsKey = string.Join(",", fields);
            byte[] cached = _source.Cached($"statuses:{fieldsKey}", () =>
            {
                Dictionary<string, object?> all = new();
                foreach (TorrentData torrent in _source.Torrents)
                {
                    all[torrent.Hash] = BuildStatus(torrent, fields);
                }

                return JsonSerializer.SerializeToUtf8Bytes(all, JsonOptions);
            });
            await WriteResultAsync(ctx, id, cached);
            return;
        }

        Dictionary<string, object?> selected = new();
        foreach (TorrentData torrent in _source.Torrents)
        {
            if (filter.Contains(torrent.Hash))
            {
                selected[torrent.Hash] = BuildStatus(torrent, fields);
            }
        }

        await WriteResultAsync(ctx, id, JsonSerializer.SerializeToUtf8Bytes(selected, JsonOptions));
    }

    private async Task HandleTorrentStatusAsync(HttpContext ctx, int id, JsonElement parameters)
    {
        string hash = ReadStringParam(parameters, 0) ?? string.Empty;
        string[] fields = ReadFields(parameters, 1) ?? AllFields;
        TorrentData? torrent = _source.Find(hash);
        if (torrent is null)
        {
            await WriteErrorAsync(ctx, id, $"KeyError: '{hash}'");
            return;
        }

        await WriteResultAsync(ctx, id, JsonSerializer.SerializeToUtf8Bytes(BuildStatus(torrent, fields), JsonOptions));
    }

    private async Task HandleTorrentFilesAsync(HttpContext ctx, int id, JsonElement parameters)
    {
        string hash = ReadStringParam(parameters, 0) ?? string.Empty;
        TorrentData? torrent = _source.Find(hash);
        if (torrent is null)
        {
            await WriteErrorAsync(ctx, id, $"KeyError: '{hash}'");
            return;
        }

        byte[] body = _source.Cached($"files:{torrent.Index}", () =>
            JsonSerializer.SerializeToUtf8Bytes(BuildFilesTree(torrent), JsonOptions));
        await WriteResultAsync(ctx, id, body);
    }

    private Dictionary<string, object?> BuildStatus(TorrentData torrent, string[] fields)
    {
        HashSet<string> requested = new(fields, StringComparer.Ordinal);
        List<string> ordered = fields.Length == 0
            ? AllFields.ToList()
            : AllFields.Where(requested.Contains).ToList();

        Dictionary<string, object?> result = new(ordered.Count);
        foreach (string field in ordered)
        {
            result[field] = field switch
            {
                "hash" => torrent.Hash,
                "state" => torrent.IsCompleted ? "Seeding" : "Downloading",
                "name" => torrent.Name,
                "eta" => torrent.EtaSeconds,
                "private" => torrent.IsPrivate,
                "total_done" => torrent.Downloaded,
                "is_finished" => torrent.IsCompleted,
                "label" => torrent.Category,
                "seeding_time" => torrent.SeedingTimeSeconds,
                "ratio" => torrent.Ratio,
                "total_seeds" => 1,
                "trackers" => new List<Dictionary<string, object?>> { new() { ["url"] = torrent.TrackerUrl } },
                "download_payload_rate" => torrent.DownloadSpeed,
                "total_size" => torrent.TotalSize,
                "download_location" => torrent.SavePath,
                _ => null,
            };
        }

        return result;
    }

    private Dictionary<string, object?> BuildFilesTree(TorrentData torrent)
    {
        Dictionary<string, object?> rootContents = [];
        long offset = 0;
        double progress = torrent.Progress;

        foreach (TorrentFileData file in _source.Files(torrent.Index))
        {
            string[] parts = file.Name.Split('/', StringSplitOptions.RemoveEmptyEntries);
            Dictionary<string, object?> current = rootContents;
            List<Dictionary<string, object?>> ancestors = [];
            string path = string.Empty;

            for (int i = 0; i < parts.Length - 1; i++)
            {
                path = path.Length == 0 ? parts[i] : $"{path}/{parts[i]}";
                if (!current.TryGetValue(parts[i], out object? existing) || existing is not Dictionary<string, object?> dir)
                {
                    dir = new Dictionary<string, object?>
                    {
                        ["type"] = "dir",
                        ["priority"] = 1,
                        ["progress"] = progress,
                        ["progresses"] = new List<double>(),
                        ["size"] = 0L,
                        ["path"] = path,
                        ["contents"] = new Dictionary<string, object?>(),
                    };
                    current[parts[i]] = dir;
                }

                ancestors.Add(dir);
                current = (Dictionary<string, object?>)dir["contents"]!;
            }

            string leaf = parts.Length > 0 ? parts[^1] : file.Name;
            current[leaf] = new Dictionary<string, object?>
            {
                ["type"] = "file",
                ["index"] = file.Index,
                ["offset"] = offset,
                ["path"] = file.Name,
                ["priority"] = 1,
                ["progress"] = progress,
                ["size"] = file.Size,
            };

            foreach (Dictionary<string, object?> ancestor in ancestors)
            {
                ancestor["size"] = (long)ancestor["size"]! + file.Size;
                ((List<double>)ancestor["progresses"]!).Add(progress);
            }

            offset += file.Size;
        }

        return new Dictionary<string, object?>
        {
            ["contents"] = rootContents,
            ["type"] = "dir",
        };
    }

    private static HashSet<string>? ReadFilter(JsonElement parameters)
    {
        if (!TryGetParam(parameters, 0, out JsonElement filter))
        {
            return null;
        }

        if (filter.ValueKind is JsonValueKind.String)
        {
            string value = filter.GetString() ?? string.Empty;
            return string.IsNullOrEmpty(value) ? null : new HashSet<string>(StringComparer.OrdinalIgnoreCase) { value };
        }

        if (filter.ValueKind is JsonValueKind.Object)
        {
            if (filter.TryGetProperty("id", out JsonElement idFilter) || filter.TryGetProperty("hash", out idFilter))
            {
                HashSet<string> hashes = new(StringComparer.OrdinalIgnoreCase);
                if (idFilter.ValueKind is JsonValueKind.String)
                {
                    string? value = idFilter.GetString();
                    if (!string.IsNullOrEmpty(value))
                    {
                        hashes.Add(value);
                    }
                }
                else if (idFilter.ValueKind is JsonValueKind.Array)
                {
                    foreach (JsonElement item in idFilter.EnumerateArray())
                    {
                        if (item.ValueKind is JsonValueKind.String && !string.IsNullOrEmpty(item.GetString()))
                        {
                            hashes.Add(item.GetString()!);
                        }
                    }
                }

                return hashes;
            }

            return null;
        }

        return null;
    }

    private static string[]? ReadFields(JsonElement parameters, int index)
    {
        if (!TryGetParam(parameters, index, out JsonElement fields) || fields.ValueKind is not JsonValueKind.Array)
        {
            return null;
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

    private static bool TryGetParam(JsonElement parameters, int index, out JsonElement value)
    {
        if (parameters.ValueKind is JsonValueKind.Array && parameters.GetArrayLength() > index)
        {
            value = parameters[index];
            return true;
        }

        value = default;
        return false;
    }

    private static string? ReadStringParam(JsonElement parameters, int index)
    {
        if (!TryGetParam(parameters, index, out JsonElement value))
        {
            return null;
        }

        return value.ValueKind is JsonValueKind.String ? value.GetString() : null;
    }

    private static Task WriteResultAsync(HttpContext ctx, int id, byte[] result)
    {
        string suffix = $",\"error\":null,\"id\":{id.ToString(CultureInfo.InvariantCulture)}}}";
        return MockResponseWriter.WriteJsonAsync(ctx, "{\"result\":", result, suffix);
    }

    private static async Task WriteErrorAsync(HttpContext ctx, int id, string message)
    {
        Dictionary<string, object?> envelope = new()
        {
            ["result"] = null,
            ["error"] = new Dictionary<string, object?>
            {
                ["message"] = message,
                ["code"] = 4,
            },
            ["id"] = id,
        };

        ctx.Response.ContentType = "application/json";
        await ctx.Response.WriteAsync(JsonSerializer.Serialize(envelope, JsonOptions), ctx.RequestAborted);
    }
}
