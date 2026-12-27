using System.Text.Json;
using Cleanuparr.StressTests.Generators;

namespace Cleanuparr.StressTests.Mock;

/// <summary>
/// qBittorrent API v2 endpoints served by the same Kestrel host as the arr mock.
/// Commands are acknowledged without mutating state so repeated runs do the same work.
/// </summary>
public static class MockQBittorrentEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void Map(WebApplication app, TorrentDataGenerator generator)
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
            IEnumerable<TorrentData> torrents;
            string hashesRaw = ctx.Request.Query["hashes"].ToString();
            if (!string.IsNullOrWhiteSpace(hashesRaw))
            {
                HashSet<string> hashes = new(
                    hashesRaw.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                    StringComparer.OrdinalIgnoreCase);
                List<TorrentData> matched = [];
                foreach (string hash in hashes)
                {
                    TorrentData? torrent = generator.FindTorrent(hash);
                    if (torrent is not null)
                    {
                        matched.Add(torrent);
                    }
                }

                torrents = matched.OrderBy(torrent => torrent.Index);
            }
            else
            {
                torrents = generator.GenerateTorrents();
            }

            string filter = ctx.Request.Query["filter"].ToString();
            if (string.Equals(filter, "completed", StringComparison.OrdinalIgnoreCase))
            {
                torrents = torrents.Where(torrent => torrent.IsCompleted);
            }

            string category = ctx.Request.Query["category"].ToString();
            if (!string.IsNullOrEmpty(category))
            {
                torrents = torrents.Where(torrent => string.Equals(torrent.Category, category, StringComparison.OrdinalIgnoreCase));
            }

            int offset = ReadInt(ctx, "offset", 0);
            if (offset > 0)
            {
                torrents = torrents.Skip(offset);
            }

            int? limit = TryReadInt(ctx, "limit");
            if (limit is not null)
            {
                torrents = torrents.Take(limit.Value);
            }

            List<Dictionary<string, object?>> response = torrents.Select(BuildTorrentInfo).ToList();
            return Results.Json(response, JsonOptions);
        });

        app.MapGet("/api/v2/torrents/properties", (HttpContext ctx) =>
        {
            TorrentData? torrent = generator.FindTorrent(ReadHash(ctx));
            if (torrent is null)
            {
                return Results.NotFound();
            }

            Dictionary<string, object?> response = new()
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
            return Results.Json(response, JsonOptions);
        });

        app.MapGet("/api/v2/torrents/files", (HttpContext ctx) =>
        {
            TorrentData? torrent = generator.FindTorrent(ReadHash(ctx));
            if (torrent is null)
            {
                return Results.NotFound();
            }

            List<Dictionary<string, object?>> response = generator
                .GenerateFiles(torrent.Index)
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
            return Results.Json(response, JsonOptions);
        });

        app.MapGet("/api/v2/torrents/trackers", (HttpContext ctx) =>
        {
            TorrentData? torrent = generator.FindTorrent(ReadHash(ctx));
            if (torrent is null)
            {
                return Results.NotFound();
            }

            List<Dictionary<string, object?>> response =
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
            return Results.Json(response, JsonOptions);
        });

        app.MapGet("/api/v2/torrents/categories", () =>
        {
            Dictionary<string, object?> response = [];
            foreach (TorrentData torrent in generator.GenerateTorrents())
            {
                response[torrent.Category] = new Dictionary<string, object?>
                {
                    ["name"] = torrent.Category,
                    ["savePath"] = torrent.SavePath,
                };
            }

            return Results.Json(response, JsonOptions);
        });

        app.MapGet("/api/v2/transfer/speedLimitsMode", () => Results.Text("0"));
        app.MapGet("/api/v2/app/defaultSavePath", () => Results.Text("/downloads"));
        app.MapGet("/stress/blocklist", () => Results.Text(string.Join('\n', TorrentDataGenerator.GenerateBlocklist())));

        app.MapPost("/api/v2/app/setPreferences", () => Results.Ok());
        app.MapPost("/api/v2/torrents/createCategory", () => Results.Ok());
        app.MapPost("/api/v2/torrents/editCategory", () => Results.Ok());
        app.MapPost("/api/v2/torrents/setCategory", () => Results.Ok());
        app.MapPost("/api/v2/torrents/addTags", () => Results.Ok());
        app.MapPost("/api/v2/torrents/removeTags", () => Results.Ok());
        app.MapPost("/api/v2/torrents/delete", () => Results.Ok());
        app.MapPost("/api/v2/torrents/pause", () => Results.Ok());
        app.MapPost("/api/v2/torrents/resume", () => Results.Ok());
        app.MapPost("/api/v2/torrents/filePrio", () => Results.Ok());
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
