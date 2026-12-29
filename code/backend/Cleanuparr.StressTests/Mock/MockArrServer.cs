using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cleanuparr.Domain.Entities.Arr;
using Cleanuparr.Domain.Entities.Arr.History;
using Cleanuparr.Domain.Entities.Arr.Queue;
using Cleanuparr.Domain.Enums;
using Cleanuparr.StressTests.Generators;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.StressTests.Mock;

/// <summary>
/// In-process Kestrel server that serves generated JSON for the arr endpoints
/// Seeker and CustomFormatScoreSyncer read. Large responses stream so the mock
/// never materializes a whole library on the server side.
/// </summary>
public sealed class MockArrServer : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly WebApplication _app;

    private MockArrServer(WebApplication app, Uri baseAddress)
    {
        _app = app;
        BaseAddress = baseAddress;
    }

    public Uri BaseAddress { get; }

    public static Task<MockArrServer> StartAsync(
        SonarrDataGenerator sonarr,
        RadarrDataGenerator radarr,
        EpisodeDataGenerator episodes,
        QueueDataGenerator sonarrQueue,
        QueueDataGenerator radarrQueue,
        TorrentDataGenerator torrents,
        int port = 0,
        DownloadClientTypeName client = DownloadClientTypeName.qBittorrent,
        MockCategoryRecorder? recorder = null,
        bool mutable = false)
    {
        return StartServerAsync(
            sonarr, radarr, episodes, sonarrQueue, radarrQueue, torrents, port, client, true, true, null, recorder ?? new MockCategoryRecorder(), mutable);
    }

    public static Task<MockArrServer> StartArrAsync(
        SonarrDataGenerator sonarr,
        RadarrDataGenerator radarr,
        EpisodeDataGenerator episodes,
        QueueDataGenerator sonarrQueue,
        QueueDataGenerator radarrQueue,
        BlocklistSource blocklist,
        int port,
        MockCategoryRecorder? recorder = null,
        bool mutable = false)
    {
        return StartServerAsync(
            sonarr, radarr, episodes, sonarrQueue, radarrQueue, null, port, DownloadClientTypeName.qBittorrent, true, false, blocklist, recorder ?? new MockCategoryRecorder(), mutable);
    }

    public static Task<MockArrServer> StartClientAsync(
        TorrentDataGenerator torrents,
        DownloadClientTypeName client,
        int port,
        MockCategoryRecorder? recorder = null,
        bool mutable = false)
    {
        SonarrDataGenerator sonarr = new(0, 0);
        RadarrDataGenerator radarr = new(0, 0);
        EpisodeDataGenerator episodes = new(0, 1, 0);
        QueueDataGenerator emptyQueue = new(0, 0, isSonarr: true, 0, 1, client);
        return StartServerAsync(
            sonarr, radarr, episodes, emptyQueue, emptyQueue, torrents, port, client, false, true, null, recorder ?? new MockCategoryRecorder(), mutable);
    }

    private static async Task<MockArrServer> StartServerAsync(
        SonarrDataGenerator sonarr,
        RadarrDataGenerator radarr,
        EpisodeDataGenerator episodes,
        QueueDataGenerator sonarrQueue,
        QueueDataGenerator radarrQueue,
        TorrentDataGenerator? torrents,
        int port,
        DownloadClientTypeName client,
        bool mapArr,
        bool mapClient,
        BlocklistSource? blocklist,
        MockCategoryRecorder recorder,
        bool mutable)
    {
        WebApplicationBuilder builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            Args = [],
        });
        builder.Services.AddRouting();
        builder.WebHost.UseKestrel(options =>
        {
            options.Listen(port == 0 ? IPAddress.Loopback : IPAddress.Any, port);
        });

        WebApplication app = builder.Build();

        if (mapArr)
        {
            MapEndpoints(app, sonarr, radarr, episodes, sonarrQueue, radarrQueue, blocklist, mutable);
        }

        if (mapClient)
        {
            MapDownloadClient(app, torrents!, client, recorder, mutable);
        }

        MapCategoryChanges(app, recorder);

        await app.StartAsync();

        IServer server = app.Services.GetRequiredService<IServer>();
        IServerAddressesFeature addresses = server.Features.Get<IServerAddressesFeature>()
            ?? throw new InvalidOperationException("Kestrel did not expose server addresses");

        string address = addresses.Addresses.FirstOrDefault()
            ?? throw new InvalidOperationException("Kestrel started with no bound addresses");

        return new MockArrServer(app, new Uri(address));
    }

    private static void MapCategoryChanges(WebApplication app, MockCategoryRecorder recorder)
    {
        app.MapGet("/stress/category-changes", () => Results.Json(recorder.Snapshot(), JsonOptions));
    }

    private static void MapDownloadClient(WebApplication app, TorrentDataGenerator torrents, DownloadClientTypeName client, MockCategoryRecorder recorder, bool mutable)
    {
        switch (client)
        {
            case DownloadClientTypeName.qBittorrent:
                new MockQBittorrentEndpoints(torrents, recorder, mutable).Map(app);
                break;
            case DownloadClientTypeName.Transmission:
                new MockTransmissionEndpoints(torrents).Map(app);
                break;
            case DownloadClientTypeName.Deluge:
                new MockDelugeEndpoints(torrents).Map(app);
                break;
            case DownloadClientTypeName.uTorrent:
                new MockUTorrentEndpoints(torrents).Map(app);
                break;
            case DownloadClientTypeName.rTorrent:
                new MockRTorrentEndpoints(torrents).Map(app);
                break;
            case DownloadClientTypeName.Sabnzbd:
                new MockSabnzbdEndpoints(torrents).Map(app);
                break;
            case DownloadClientTypeName.Amule:
                new MockAmuleEndpoints(torrents).Map(app);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(client), client, "unknown download client");
        }
    }

    private static void MapEndpoints(
        WebApplication app,
        SonarrDataGenerator sonarr,
        RadarrDataGenerator radarr,
        EpisodeDataGenerator episodes,
        QueueDataGenerator sonarrQueue,
        QueueDataGenerator radarrQueue,
        BlocklistSource? blocklist,
        bool mutable)
    {
        long commandCounter = 0;
        HashSet<long> deletedQueueIds = new();
        Dictionary<QueueDataGenerator, IReadOnlyList<QueueRecord>> remainingQueues = new();
        object queueGate = new();

        app.MapGet("/api/v3/system/status", () => Results.Json(new { version = "4.0.0.0" }, JsonOptions));
        app.MapGet("/stress/blocklist", () => Results.Text(string.Join('\n', TorrentDataGenerator.GenerateBlocklist())));
        app.MapGet("/stress/blocklist-patterns", (HttpContext ctx) =>
        {
            int? patterns = int.TryParse(ctx.Request.Query["patterns"].ToString(), out int parsed) ? parsed : null;
            BlocklistSource source = blocklist ?? new BlocklistSource(42, 0, 4, 0.25, 5000);
            return Results.Text(source.GetText(patterns));
        });

        app.MapGet("/api/v3/tag", () => Results.Json(SonarrDataGenerator.GenerateTags(), JsonOptions));

        app.MapGet("/api/v3/qualityprofile", () =>
        {
            IReadOnlyList<ArrQualityProfile> profiles = SonarrDataGenerator.GenerateQualityProfiles();
            return Results.Json(profiles, JsonOptions);
        });

        app.MapGet("/api/v3/queue", (HttpContext ctx) =>
        {
            QueueDataGenerator queue = IsRadarr(ctx) ? radarrQueue : sonarrQueue;
            int page = ReadInt(ctx, "page", 1);
            int pageSize = ReadInt(ctx, "pageSize", 200);
            QueueListResponse response;
            if (!mutable)
            {
                response = queue.GeneratePage(page, pageSize);
            }
            else
            {
                lock (queueGate)
                {
                    if (!remainingQueues.TryGetValue(queue, out IReadOnlyList<QueueRecord>? remaining))
                    {
                        remaining = BuildRemainingQueue(queue, deletedQueueIds);
                        remainingQueues[queue] = remaining;
                    }

                    response = Page(remaining, page, pageSize);
                }
            }

            return Results.Json(response, JsonOptions);
        });

        app.MapGet("/api/v3/series", async (HttpContext ctx) =>
        {
            await StreamJsonArrayAsync(ctx, sonarr.GenerateSeries());
        });

        app.MapGet("/api/v3/series/{id:long}", (long id) =>
        {
            SearchableSeries? series = sonarr.FindSeriesById(id);
            return series is null ? Results.NotFound() : Results.Json(series, JsonOptions);
        });

        app.MapGet("/api/v3/movie", async (HttpContext ctx) =>
        {
            await StreamJsonArrayAsync(ctx, radarr.GenerateMovies());
        });

        app.MapGet("/api/v3/movie/{id:long}", (long id) =>
        {
            SearchableMovie? movie = radarr.FindMovieById(id);
            return movie is null ? Results.NotFound() : Results.Json(movie, JsonOptions);
        });

        app.MapGet("/api/v3/moviefile", async (HttpContext ctx) =>
        {
            List<MediaFileScore> scores = [];
            foreach (string? rawId in ctx.Request.Query["movieFileIds"])
            {
                if (long.TryParse(rawId, out long id))
                {
                    scores.Add(new MediaFileScore { Id = id, CustomFormatScore = RadarrDataGenerator.GetMovieFileScore(id) });
                }
            }

            await JsonSerializer.SerializeAsync(ctx.Response.Body, scores, JsonOptions, ctx.RequestAborted);
        });

        app.MapGet("/api/v3/episode", async (HttpContext ctx) =>
        {
            string? seriesIdRaw = ctx.Request.Query["seriesId"].ToString();
            List<long> episodeIds = ParseLongs(ctx.Request.Query["episodeIds"]);

            if (!string.IsNullOrEmpty(seriesIdRaw))
            {
                if (!long.TryParse(seriesIdRaw, out long seriesId))
                {
                    ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }

                await StreamJsonArrayAsync(ctx, episodes.GenerateEpisodes(seriesId));
                return;
            }

            if (episodeIds.Count > 0)
            {
                IEnumerable<SearchableEpisode> found = episodeIds
                    .Select(episodes.FindEpisodeById)
                    .OfType<SearchableEpisode>();
                await StreamJsonArrayAsync(ctx, found);
                return;
            }

            await StreamJsonArrayAsync(ctx, Array.Empty<SearchableEpisode>());
        });

        app.MapGet("/api/v3/episodefile", async (HttpContext ctx) =>
        {
            string? seriesIdRaw = ctx.Request.Query["seriesId"].ToString();
            List<long> fileIds = ParseLongs(ctx.Request.Query["episodeFileIds"]);

            if (!string.IsNullOrEmpty(seriesIdRaw))
            {
                if (!long.TryParse(seriesIdRaw, out long seriesId))
                {
                    ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }

                await StreamJsonArrayAsync(ctx, episodes.GenerateEpisodeFiles(seriesId));
                return;
            }

            if (fileIds.Count > 0)
            {
                List<MediaFileScore> scores = [];
                foreach (long fileId in fileIds)
                {
                    ArrEpisodeFile? file = episodes.FindEpisodeFileById(fileId);
                    if (file is not null)
                    {
                        scores.Add(new MediaFileScore { Id = file.Id, CustomFormatScore = file.CustomFormatScore });
                    }
                }

                await JsonSerializer.SerializeAsync(ctx.Response.Body, scores, JsonOptions, ctx.RequestAborted);
                return;
            }

            await StreamJsonArrayAsync(ctx, Array.Empty<ArrEpisodeFile>());
        });

        app.MapGet("/api/v3/wanted/missing", (HttpContext ctx) => BuildWantedResponse(ctx, radarr, episodes, "missing"));
        app.MapGet("/api/v3/wanted/cutoff", (HttpContext ctx) => BuildWantedResponse(ctx, radarr, episodes, "cutoff"));

        app.MapGet("/api/v3/history/since", () => Results.Json(Array.Empty<ArrHistoryRecord>(), JsonOptions));

        app.MapGet("/api/v3/command", () => Results.Json(Array.Empty<object>(), JsonOptions));

        app.MapPost("/api/v3/command", () =>
        {
            long id = Interlocked.Increment(ref commandCounter);
            return Results.Json(new { id }, JsonOptions);
        });

        app.MapGet("/api/v3/command/{id:long}", (long id) =>
        {
            return Results.Json(new { id, status = "completed", message = (string?)null, name = (string?)null }, JsonOptions);
        });

        app.MapDelete("/api/v3/queue/{id:long}", (long id) =>
        {
            if (mutable)
            {
                lock (queueGate)
                {
                    deletedQueueIds.Add(id);
                    remainingQueues.Clear();
                }
            }

            return Results.Ok();
        });
    }

    private static IReadOnlyList<QueueRecord> BuildRemainingQueue(
        QueueDataGenerator queue,
        HashSet<long> deletedQueueIds)
    {
        List<QueueRecord> records = [];
        for (int index = 0; index < queue.QueueSize; index++)
        {
            QueueRecord record = queue.GenerateRecord(index);
            if (!deletedQueueIds.Contains(record.Id))
            {
                records.Add(record);
            }
        }

        return records;
    }

    private static QueueListResponse Page(IReadOnlyList<QueueRecord> records, int page, int pageSize)
    {
        int resolvedPage = page < 1 ? 1 : page;
        int resolvedSize = pageSize < 1 ? 200 : pageSize;
        long start = (long)(resolvedPage - 1) * resolvedSize;
        if (start >= records.Count)
        {
            return new QueueListResponse { TotalRecords = records.Count, Records = [] };
        }

        int count = Math.Min(resolvedSize, records.Count - (int)start);
        List<QueueRecord> pageRecords = new(count);
        for (int offset = 0; offset < count; offset++)
        {
            pageRecords.Add(records[(int)start + offset]);
        }

        return new QueueListResponse { TotalRecords = records.Count, Records = pageRecords };
    }

    private static IResult BuildWantedResponse(
        HttpContext ctx,
        RadarrDataGenerator radarr,
        EpisodeDataGenerator episodes,
        string kind)
    {
        int page = ReadInt(ctx, "page", 1);
        int pageSize = ReadInt(ctx, "pageSize", 1000);
        if (page < 1)
        {
            page = 1;
        }

        if (pageSize < 1)
        {
            pageSize = 1000;
        }

        string? monitoredRaw = ctx.Request.Query["monitored"].ToString();
        bool? monitoredFilter = bool.TryParse(monitoredRaw, out bool parsedMonitored) ? parsedMonitored : null;

        int skip = (page - 1) * pageSize;

        if (IsRadarr(ctx))
        {
            int total = 0;
            List<SearchableMovie> records = [];
            foreach (SearchableMovie movie in EnumerateMovies(radarr, kind, monitoredFilter))
            {
                if (total >= skip && records.Count < pageSize)
                {
                    records.Add(movie);
                }

                total++;
            }

            object response = new ArrPagedResponse<SearchableMovie> { TotalRecords = total, Records = records };
            return WriteTypedJson(response);
        }

        int sonarrTotal = 0;
        List<SearchableEpisode> episodeRecords = [];
        foreach (SearchableEpisode episode in EnumerateEpisodes(episodes, kind, monitoredFilter))
        {
            if (sonarrTotal >= skip && episodeRecords.Count < pageSize)
            {
                episodeRecords.Add(episode);
            }

            sonarrTotal++;
        }

        object sonarrResponse = new ArrPagedResponse<SearchableEpisode> { TotalRecords = sonarrTotal, Records = episodeRecords };
        return WriteTypedJson(sonarrResponse);
    }

    private static IResult WriteTypedJson(object value)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, value.GetType(), JsonOptions);
        return Results.Bytes(bytes, "application/json");
    }

    private static IEnumerable<SearchableMovie> EnumerateMovies(RadarrDataGenerator radarr, string kind, bool? monitored)
    {
        if (monitored is null)
        {
            return radarr.EnumerateWanted(kind, true).Concat(radarr.EnumerateWanted(kind, false));
        }

        return radarr.EnumerateWanted(kind, monitored.Value);
    }

    private static IEnumerable<SearchableEpisode> EnumerateEpisodes(EpisodeDataGenerator episodes, string kind, bool? monitored)
    {
        if (monitored is null)
        {
            return episodes.EnumerateWanted(kind, true).Concat(episodes.EnumerateWanted(kind, false));
        }

        return episodes.EnumerateWanted(kind, monitored.Value);
    }

    private static bool IsRadarr(HttpContext ctx)
    {
        string apiKey = ctx.Request.Headers["x-api-key"].ToString();
        if (apiKey.Contains("radarr", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (apiKey.Contains("sonarr", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (ctx.Request.Query.ContainsKey("includeUnknownMovieItems"))
        {
            return true;
        }

        return false;
    }

    private static int ReadInt(HttpContext ctx, string key, int fallback)
    {
        string raw = ctx.Request.Query[key].ToString();
        return int.TryParse(raw, out int value) ? value : fallback;
    }

    private static List<long> ParseLongs(Microsoft.Extensions.Primitives.StringValues values)
    {
        List<long> result = [];
        foreach (string? value in values)
        {
            if (long.TryParse(value, out long parsed))
            {
                result.Add(parsed);
            }
        }

        return result;
    }

    private static async Task StreamJsonArrayAsync<T>(HttpContext ctx, IEnumerable<T> source)
    {
        ctx.Response.ContentType = "application/json";
        Stream body = ctx.Response.Body;
        await body.WriteAsync(Encoding.UTF8.GetBytes("["), ctx.RequestAborted);
        bool first = true;
        foreach (T item in source)
        {
            if (!first)
            {
                await body.WriteAsync(Encoding.UTF8.GetBytes(","), ctx.RequestAborted);
            }

            await JsonSerializer.SerializeAsync(body, item, JsonOptions, ctx.RequestAborted);
            first = false;
        }

        await body.WriteAsync(Encoding.UTF8.GetBytes("]"), ctx.RequestAborted);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
