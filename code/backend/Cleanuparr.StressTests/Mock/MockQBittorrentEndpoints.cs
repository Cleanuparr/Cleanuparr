using System.Text.Json;
using Cleanuparr.StressTests.Generators;

namespace Cleanuparr.StressTests.Mock;

/// <summary>
/// qBittorrent API v2 endpoints served by the same Kestrel host as the arr mock.
/// Commands are acknowledged without mutating state so repeated runs do the same work.
/// </summary>
public sealed class MockQBittorrentEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly MockClientSource _source;
    private readonly MockCategoryRecorder _recorder;

    public MockQBittorrentEndpoints(
        TorrentDataGenerator generator,
        MockCategoryRecorder? recorder = null,
        bool mutable = false)
    {
        _source = new MockClientSource(generator, mutable);
        _recorder = recorder ?? new MockCategoryRecorder();
    }

    public void Map(WebApplication app)
    {
        app.MapGet("/version/api", () => Results.Text("25"));
        app.MapGet("/version/api_min", () => Results.Text("25"));
        app.MapGet("/api/v2/app/webapiVersion", () => Results.Text("2.11.4"));
        app.MapGet("/api/v2/app/version", () => Results.Text("v5.0.0"));

        app.MapPost("/api/v2/auth/login", async (HttpContext ctx) =>
        {
            IFormCollection form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
            string username = form["username"].ToString();
            if (string.IsNullOrEmpty(username))
            {
                return Results.Text("Fails.");
            }

            ctx.Response.Cookies.Append("SID", "stress");
            return Results.Text("Ok.");
        });

        app.MapGet("/api/v2/torrents/info", (HttpContext ctx) =>
        {
            string hashesRaw = ctx.Request.Query["hashes"].ToString();
            string filter = ctx.Request.Query["filter"].ToString();
            string category = ctx.Request.Query["category"].ToString();
            int offset = ReadInt(ctx, "offset", 0);
            int? limit = TryReadInt(ctx, "limit");

            if (string.IsNullOrWhiteSpace(hashesRaw)
                && (string.IsNullOrEmpty(filter) || string.Equals(filter, "all", StringComparison.OrdinalIgnoreCase))
                && string.IsNullOrEmpty(category)
                && offset == 0
                && limit is null)
            {
                byte[] body = _source.Cached("torrents", () =>
                    JsonSerializer.SerializeToUtf8Bytes(_source.Torrents.Select(BuildTorrentInfo).ToList(), JsonOptions));
                return Results.Bytes(body, "application/json");
            }

            IEnumerable<TorrentData> torrents;
            if (!string.IsNullOrWhiteSpace(hashesRaw))
            {
                HashSet<string> hashes = new(
                    hashesRaw.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                    StringComparer.OrdinalIgnoreCase);
                List<TorrentData> matched = [];
                foreach (string hash in hashes)
                {
                    TorrentData? torrent = _source.Find(hash);
                    if (torrent is not null)
                    {
                        matched.Add(torrent);
                    }
                }

                torrents = matched.OrderBy(torrent => torrent.Index);
            }
            else
            {
                torrents = _source.Torrents;
            }

            if (string.Equals(filter, "completed", StringComparison.OrdinalIgnoreCase))
            {
                torrents = torrents.Where(torrent => torrent.IsCompleted);
            }

            if (!string.IsNullOrEmpty(category))
            {
                torrents = torrents.Where(torrent => string.Equals(torrent.Category, category, StringComparison.OrdinalIgnoreCase));
            }

            if (offset > 0)
            {
                torrents = torrents.Skip(offset);
            }

            if (limit is not null)
            {
                torrents = torrents.Take(limit.Value);
            }

            List<Dictionary<string, object?>> response = torrents.Select(BuildTorrentInfo).ToList();
            return Results.Json(response, JsonOptions);
        });

        app.MapGet("/api/v2/torrents/properties", (HttpContext ctx) =>
        {
            TorrentData? torrent = _source.Find(ReadHash(ctx));
            if (torrent is null)
            {
                return Results.NotFound();
            }

            byte[] body = _source.Cached($"properties:{torrent.Index}", () =>
                JsonSerializer.SerializeToUtf8Bytes(BuildProperties(torrent), JsonOptions));
            return Results.Bytes(body, "application/json");
        });

        app.MapGet("/api/v2/torrents/files", (HttpContext ctx) =>
        {
            TorrentData? torrent = _source.Find(ReadHash(ctx));
            if (torrent is null)
            {
                return Results.NotFound();
            }

            byte[] body = _source.Cached($"files:{torrent.Index}", () =>
            {
                List<Dictionary<string, object?>> files = _source
                    .Files(torrent.Index)
                    .Select(file => new Dictionary<string, object?>
                    {
                        ["index"] = file.Index,
                        ["name"] = file.Name,
                        ["size"] = file.Size,
                        ["progress"] = torrent.Progress,
                        ["priority"] = 1,
                        ["is_seed"] = torrent.IsCompleted,
                        ["piece_range"] = new[] { 0, 1 },
                        ["availability"] = 1.0,
                    })
                    .ToList();
                return JsonSerializer.SerializeToUtf8Bytes(files, JsonOptions);
            });
            return Results.Bytes(body, "application/json");
        });

        app.MapGet("/api/v2/torrents/trackers", (HttpContext ctx) =>
        {
            TorrentData? torrent = _source.Find(ReadHash(ctx));
            if (torrent is null)
            {
                return Results.NotFound();
            }

            byte[] body = _source.Cached($"trackers:{torrent.Index}", () =>
                JsonSerializer.SerializeToUtf8Bytes(BuildTrackers(torrent), JsonOptions));
            return Results.Bytes(body, "application/json");
        });

        app.MapGet("/api/v2/torrents/categories", () =>
        {
            byte[] body = _source.Cached("categories", () =>
            {
                Dictionary<string, object?> response = [];
                foreach (TorrentData torrent in _source.Torrents)
                {
                    response[torrent.Category] = new Dictionary<string, object?>
                    {
                        ["name"] = torrent.Category,
                        ["savePath"] = torrent.SavePath,
                    };
                }

                return JsonSerializer.SerializeToUtf8Bytes(response, JsonOptions);
            });
            return Results.Bytes(body, "application/json");
        });

        app.MapGet("/api/v2/transfer/speedLimitsMode", () => Results.Text("0"));
        app.MapGet("/api/v2/app/defaultSavePath", () => Results.Text("/downloads"));

        app.MapPost("/api/v2/app/setPreferences", () => Results.Ok());
        app.MapPost("/api/v2/torrents/createCategory", () => Results.Ok());
        app.MapPost("/api/v2/torrents/editCategory", () => Results.Ok());
        app.MapPost("/api/v2/torrents/setCategory", async (HttpContext ctx) =>
        {
            IFormCollection form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
            string category = form["category"].ToString();
            foreach (string hash in SplitHashes(form["hashes"].ToString()))
            {
                _recorder.Record(hash, category, isTag: false);
                _source.SetCategory(hash, category);
            }

            return Results.Ok();
        });
        app.MapPost("/api/v2/torrents/addTags", async (HttpContext ctx) =>
        {
            IFormCollection form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
            string tags = form["tags"].ToString();
            foreach (string hash in SplitHashes(form["hashes"].ToString()))
            {
                _recorder.Record(hash, tags, isTag: true);
            }

            return Results.Ok();
        });
        app.MapPost("/api/v2/torrents/removeTags", () => Results.Ok());
        app.MapPost("/api/v2/torrents/delete", async (HttpContext ctx) =>
        {
            IFormCollection form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
            foreach (string hash in SplitHashes(form["hashes"].ToString()))
            {
                _source.Delete(hash);
            }

            return Results.Ok();
        });
        app.MapPost("/api/v2/torrents/pause", () => Results.Ok());
        app.MapPost("/api/v2/torrents/resume", () => Results.Ok());
        app.MapPost("/api/v2/torrents/filePrio", () => Results.Ok());
    }

    private static Dictionary<string, object?> BuildProperties(TorrentData torrent)
    {
        return new Dictionary<string, object?>
        {
            ["save_path"] = torrent.SavePath,
            ["creation_date"] = torrent.AddedOn.ToUnixTimeSeconds(),
            ["comment"] = string.Empty,
            ["total_size"] = torrent.TotalSize,
            ["total_wasted"] = 0,
            ["total_uploaded"] = 0,
            ["total_uploaded_session"] = 0,
            ["total_downloaded"] = torrent.Downloaded,
            ["total_downloaded_session"] = torrent.Downloaded,
            ["up_limit"] = -1,
            ["dl_limit"] = -1,
            ["time_elapsed"] = 86400,
            ["seeding_time"] = torrent.SeedingTimeSeconds,
            ["nb_connections"] = 1,
            ["nb_connections_limit"] = 50,
            ["share_ratio"] = torrent.Ratio,
            ["addition_date"] = torrent.AddedOn.ToUnixTimeSeconds(),
            ["completion_date"] = torrent.CompletedOn?.ToUnixTimeSeconds() ?? 0,
            ["created_by"] = "stress",
            ["dl_speed_avg"] = torrent.DownloadSpeed,
            ["dl_speed"] = torrent.DownloadSpeed,
            ["up_speed_avg"] = 0,
            ["up_speed"] = 0,
            ["eta"] = torrent.EtaSeconds,
            ["last_seen"] = torrent.LastActivity.ToUnixTimeSeconds(),
            ["peers"] = 0,
            ["peers_total"] = 0,
            ["seeds"] = 1,
            ["seeds_total"] = 1,
            ["piece_size"] = 1024 * 1024,
            ["pieces_have"] = 1,
            ["pieces_num"] = 1,
            ["reannounce"] = 1800,
            ["is_private"] = torrent.IsPrivate,
        };
    }

    private static List<Dictionary<string, object?>> BuildTrackers(TorrentData torrent)
    {
        return
        [
            new Dictionary<string, object?>
            {
                ["url"] = torrent.TrackerUrl,
                ["status"] = 2,
                ["tier"] = 0,
                ["num_peers"] = 1,
                ["num_seeds"] = 1,
                ["num_leeches"] = 0,
                ["num_downloaded"] = 1,
                ["msg"] = string.Empty,
            },
            new Dictionary<string, object?>
            {
                ["url"] = "** [DHT] **",
                ["status"] = 0,
                ["tier"] = 1,
                ["num_peers"] = 0,
                ["msg"] = string.Empty,
            },
        ];
    }

    private static Dictionary<string, object?> BuildTorrentInfo(TorrentData torrent)
    {
        return new Dictionary<string, object?>
        {
            ["hash"] = torrent.Hash,
            ["name"] = torrent.Name,
            ["magnet_uri"] = $"magnet:?xt=urn:btih:{torrent.Hash}",
            ["size"] = torrent.TotalSize,
            ["progress"] = torrent.Progress,
            ["dlspeed"] = torrent.DownloadSpeed,
            ["upspeed"] = 0,
            ["priority"] = 1,
            ["num_seeds"] = 1,
            ["num_complete"] = 1,
            ["num_leechs"] = 0,
            ["num_incomplete"] = 0,
            ["ratio"] = torrent.Ratio,
            ["eta"] = torrent.EtaSeconds,
            ["state"] = TorrentDataGenerator.GetState(torrent.Profile),
            ["seq_dl"] = false,
            ["f_l_piece_prio"] = false,
            ["category"] = torrent.Category,
            ["tags"] = string.Join(", ", torrent.Tags),
            ["super_seeding"] = false,
            ["force_start"] = false,
            ["save_path"] = torrent.SavePath,
            ["added_on"] = torrent.AddedOn.ToUnixTimeSeconds(),
            ["completion_on"] = torrent.CompletedOn?.ToUnixTimeSeconds() ?? 0,
            ["tracker"] = torrent.TrackerUrl,
            ["dl_limit"] = -1,
            ["up_limit"] = -1,
            ["downloaded"] = torrent.Downloaded,
            ["uploaded"] = 0,
            ["downloaded_session"] = torrent.Downloaded,
            ["uploaded_session"] = 0,
            ["amount_left"] = torrent.TotalSize - torrent.Downloaded,
            ["completed"] = torrent.Downloaded,
            ["ratio_limit"] = -2,
            ["seen_complete"] = torrent.LastActivity.ToUnixTimeSeconds(),
            ["last_activity"] = torrent.LastActivity.ToUnixTimeSeconds(),
            ["time_active"] = 86400,
            ["auto_tmm"] = false,
            ["total_size"] = torrent.TotalSize,
            ["seeding_time"] = torrent.SeedingTimeSeconds,
            ["content_path"] = $"{torrent.SavePath}/{torrent.Name}",
        };
    }

    private static IReadOnlyList<string> SplitHashes(string raw)
    {
        return raw.Split(['|', ',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static string ReadHash(HttpContext ctx)
    {
        return ctx.Request.Query["hash"].ToString();
    }

    private static int ReadInt(HttpContext ctx, string key, int fallback)
    {
        int? value = TryReadInt(ctx, key);
        return value ?? fallback;
    }

    private static int? TryReadInt(HttpContext ctx, string key)
    {
        string raw = ctx.Request.Query[key].ToString();
        return int.TryParse(raw, out int value) ? value : null;
    }
}
