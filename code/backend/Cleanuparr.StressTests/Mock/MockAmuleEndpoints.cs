using System.Globalization;
using System.Text.Json;
using Cleanuparr.StressTests.Generators;

namespace Cleanuparr.StressTests.Mock;

/// <summary>
/// amuleapi REST endpoints served by the same Kestrel host as the arr mock.
/// Every mutation is acknowledged without changing the download or shared list.
/// </summary>
public sealed class MockAmuleEndpoints
{
    private const string Token = "stress-token";
    private const string CategoryPrefix = "stress-cat-";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly MockClientSource _source;
    private readonly long _nowUnix;
    private readonly Lazy<List<Dictionary<string, object?>>> _downloads;
    private readonly Lazy<List<Dictionary<string, object?>>> _shared;

    public MockAmuleEndpoints(TorrentDataGenerator generator)
    {
        _source = new MockClientSource(generator);
        _nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        _downloads = new Lazy<List<Dictionary<string, object?>>>(() =>
            _source.Torrents.Where(torrent => !torrent.IsCompleted).Select(BuildDownload).ToList());
        _shared = new Lazy<List<Dictionary<string, object?>>>(() =>
            _source.Torrents.Where(torrent => torrent.IsCompleted).Select(BuildShared).ToList());
    }

    public void Map(WebApplication app)
    {
        app.MapGet("/api/v1/health", () =>
            Results.Text("{\"status\":\"ok\",\"ec_connected\":true,\"snapshot_ready\":true}", "application/json"));

        app.MapGet("/api/v1/version", () =>
            Results.Text("{\"amuleapi_version\":\"3.2.0\"}", "application/json"));

        app.MapPost("/api/v1/auth/login", async (HttpContext ctx) =>
        {
            string password = string.Empty;
            try
            {
                using JsonDocument document = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
                if (document.RootElement.TryGetProperty("password", out JsonElement passwordElement)
                    && passwordElement.ValueKind is JsonValueKind.String)
                {
                    password = passwordElement.GetString() ?? string.Empty;
                }
            }
            catch (JsonException)
            {
                ctx.Response.StatusCode = 400;
                return;
            }

            if (string.IsNullOrEmpty(password))
            {
                ctx.Response.StatusCode = 401;
                await ctx.Response.WriteAsync("{\"error\":{\"code\":\"invalid_credentials\",\"message\":\"password is empty\"}}", ctx.RequestAborted);
                return;
            }

            long expiresAt = DateTimeOffset.UtcNow.AddHours(24).ToUnixTimeSeconds();
            ctx.Response.ContentType = "application/json";
            await ctx.Response.WriteAsync(
                $"{{\"token\":\"{Token}\",\"role\":\"admin\",\"expires_at\":{expiresAt.ToString(CultureInfo.InvariantCulture)},\"session_id\":\"stress\"}}",
                ctx.RequestAborted);
        });

        app.MapGet("/api/v1/downloads", (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Unauthorized();
            }

            return Results.Bytes(SerializeList("downloads", _downloads.Value, ReadLimit(ctx)), "application/json");
        });

        app.MapGet("/api/v1/shared", (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Unauthorized();
            }

            return Results.Bytes(SerializeList("shared", _shared.Value, ReadLimit(ctx)), "application/json");
        });

        app.MapGet("/api/v1/shared/{hash}", (HttpContext ctx, string hash) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Unauthorized();
            }

            TorrentData? torrent = _source.Find(hash);
            if (torrent is null || !torrent.IsCompleted)
            {
                return Results.Text("{\"error\":{\"code\":\"not_found\",\"message\":\"shared file not found\"}}", "application/json", statusCode: 404);
            }

            Dictionary<string, object?> detail = BuildShared(torrent);
            detail["ecid"] = (int)(torrent.Index + 1);
            detail["directory"] = CategorySavePath(torrent.Category);
            return Results.Bytes(JsonSerializer.SerializeToUtf8Bytes(detail, JsonOptions), "application/json");
        });

        app.MapGet("/api/v1/preferences", (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Unauthorized();
            }

            return Results.Text(
                "{\"general\":{},\"directories\":{\"incoming_path\":\"/downloads/incoming\",\"temp_path\":\"/downloads/temp\"}}",
                "application/json");
        });

        app.MapGet("/api/v1/categories", (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Unauthorized();
            }

            return Results.Text(
                "{\"categories\":[{\"index\":0,\"name\":\"stress-cat-0\",\"save_path\":\"/downloads/stress-cat-0\"},{\"index\":1,\"name\":\"stress-cat-1\",\"save_path\":\"/downloads/stress-cat-1\"},{\"index\":2,\"name\":\"stress-cat-2\",\"save_path\":\"/downloads/stress-cat-2\"}],\"total\":3}",
                "application/json");
        });

        app.MapPatch("/api/v1/downloads/{hash}", (HttpContext ctx, string hash) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Unauthorized();
            }

            return Results.Ok();
        });

        app.MapDelete("/api/v1/downloads/{hash}", (HttpContext ctx, string hash) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Unauthorized();
            }

            return Results.Ok();
        });

        app.MapDelete("/api/v1/shared/{hash}", (HttpContext ctx, string hash) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Unauthorized();
            }

            return Results.Ok();
        });
    }

    private Dictionary<string, object?> BuildDownload(TorrentData torrent)
    {
        int availableSources = torrent.Profile is TorrentLoadProfile.StalledDownloading ? 0 : 1;

        return new Dictionary<string, object?>
        {
            ["hash"] = torrent.Hash,
            ["name"] = torrent.Name,
            ["size_bytes"] = torrent.TotalSize,
            ["completed_bytes"] = torrent.Downloaded,
            ["speed_bytes_per_second"] = torrent.DownloadSpeed,
            ["status"] = "downloading",
            ["priority"] = "normal",
            ["category_index"] = CategoryIndex(torrent.Category),
            ["sources"] = new Dictionary<string, object?>
            {
                ["total"] = availableSources,
                ["unavailable"] = 0,
                ["a4af"] = 0,
            },
            ["progress"] = new Dictionary<string, object?>
            {
                ["percent"] = torrent.Progress * 100.0,
            },
        };
    }

    private Dictionary<string, object?> BuildShared(TorrentData torrent)
    {
        long uploaded = (long)Math.Round(torrent.TotalSize * torrent.Ratio);
        return new Dictionary<string, object?>
        {
            ["hash"] = torrent.Hash,
            ["name"] = torrent.Name,
            ["size_bytes"] = torrent.TotalSize,
            ["incomplete"] = false,
            ["uploaded_bytes_total"] = uploaded,
            ["last_upload_at"] = torrent.LastActivity.ToUnixTimeSeconds(),
            ["shared_since_at"] = _nowUnix - torrent.SeedingTimeSeconds,
        };
    }

    private byte[] SerializeList(string field, List<Dictionary<string, object?>> items, int? limit)
    {
        if (limit is null || limit.Value <= 0 || limit.Value >= items.Count)
        {
            return _source.Cached(field, () => SerializeItems(field, items, items.Count));
        }

        return SerializeItems(field, items.Take(limit.Value).ToList(), items.Count);
    }

    private static byte[] SerializeItems(string field, List<Dictionary<string, object?>> items, int total)
    {
        return JsonSerializer.SerializeToUtf8Bytes(
            new Dictionary<string, object?> { [field] = items, ["total"] = total },
            JsonOptions);
    }

    private static bool IsAuthorized(HttpContext ctx)
    {
        return string.Equals(ctx.Request.Headers.Authorization.ToString(), $"Bearer {Token}", StringComparison.Ordinal);
    }

    private static IResult Unauthorized()
    {
        return Results.Text(
            "{\"error\":{\"code\":\"unauthorized\",\"message\":\"missing or invalid token\"}}",
            "application/json",
            statusCode: 401);
    }

    private static int? ReadLimit(HttpContext ctx)
    {
        string raw = ctx.Request.Query["limit"].ToString();
        return int.TryParse(raw, out int value) ? value : null;
    }

    private static int CategoryIndex(string category)
    {
        if (category.StartsWith(CategoryPrefix, StringComparison.Ordinal)
            && int.TryParse(category[CategoryPrefix.Length..], out int index))
        {
            return index;
        }

        return 0;
    }

    private static string CategorySavePath(string category)
    {
        return $"/downloads/{category}";
    }
}
