using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cleanuparr.Domain.Entities.Arr;
using Cleanuparr.Domain.Entities.Arr.Queue;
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
/// Seeker/CustomFormatScoreSyncer hit. Responses stream from IAsyncEnumerable
/// so the mock never materializes a whole library on the server side:
/// the memory we measure is the client's, not the mock's.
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

    public static async Task<MockArrServer> StartAsync(
        SonarrDataGenerator? sonarr,
        RadarrDataGenerator? radarr,
        EpisodeDataGenerator? episodes,
        int port = 0)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.UseKestrel(options =>
        {
            options.Listen(IPAddress.Any, port);
        });

        WebApplication app = builder.Build();

        MapEndpoints(app, sonarr, radarr, episodes);

        await app.StartAsync();

        IServer server = app.Services.GetRequiredService<IServer>();
        IServerAddressesFeature addresses = server.Features.Get<IServerAddressesFeature>()
            ?? throw new InvalidOperationException("Kestrel did not expose server addresses");

        string address = addresses.Addresses.FirstOrDefault()
            ?? throw new InvalidOperationException("Kestrel started with no bound addresses");

        return new MockArrServer(app, new Uri(address));
    }

    private static void MapEndpoints(
        WebApplication app,
        SonarrDataGenerator? sonarr,
        RadarrDataGenerator? radarr,
        EpisodeDataGenerator? episodes)
    {
        app.MapGet("/api/v3/system/status", () => Results.Json(new { version = "4.0.0.0" }));

        app.MapGet("/api/v3/tag", () => Results.Json(Array.Empty<Tag>()));

        app.MapGet("/api/v3/queue", () => Results.Json(new QueueListResponse
        {
            TotalRecords = 0,
            Records = Array.Empty<QueueRecord>(),
        }));

        app.MapGet("/api/v3/qualityprofile", async (HttpContext ctx) =>
        {
            IAsyncEnumerable<ArrQualityProfile> profiles =
                sonarr?.GenerateQualityProfilesAsync()
                ?? StaticRadarrProfiles();
            await StreamJsonArrayAsync(ctx, profiles);
        });

        if (sonarr is not null)
        {
            app.MapGet("/api/v3/series", async (HttpContext ctx) =>
            {
                await StreamJsonArrayAsync(ctx, sonarr.GenerateSeriesAsync());
            });
        }

        if (radarr is not null)
        {
            app.MapGet("/api/v3/movie", async (HttpContext ctx) =>
            {
                await StreamJsonArrayAsync(ctx, radarr.GenerateMoviesAsync());
            });

            app.MapGet("/api/v3/moviefile", async (HttpContext ctx) =>
            {
                await StreamJsonArrayAsync(ctx, GenerateMovieFileScoresAsync(ctx.Request.Query["movieFileIds"]));
            });
        }

        if (episodes is not null)
        {
            app.MapGet("/api/v3/episode", async (HttpContext ctx) =>
            {
                if (!long.TryParse(ctx.Request.Query["seriesId"], out long seriesId))
                {
                    ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }
                await StreamJsonArrayAsync(ctx, episodes.GenerateEpisodesAsync(seriesId));
            });

            app.MapGet("/api/v3/episodefile", async (HttpContext ctx) =>
            {
                if (!long.TryParse(ctx.Request.Query["seriesId"], out long seriesId))
                {
                    ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }
                await StreamJsonArrayAsync(ctx, episodes.GenerateEpisodeFilesAsync(seriesId));
            });
        }

        app.MapPost("/api/v3/command", () => Results.Json(new { id = 1L }));
    }

    private static async IAsyncEnumerable<MediaFileScore> GenerateMovieFileScoresAsync(Microsoft.Extensions.Primitives.StringValues ids)
    {
        await Task.CompletedTask;
        foreach (string? idString in ids)
        {
            if (long.TryParse(idString, out long id))
            {
                yield return new MediaFileScore { Id = id, CustomFormatScore = (int)(id % 300) - 50 };
            }
        }
    }

    private static async IAsyncEnumerable<ArrQualityProfile> StaticRadarrProfiles()
    {
        await Task.CompletedTask;
        yield return new ArrQualityProfile { Id = 1, Name = "Any", CutoffFormatScore = 0 };
        yield return new ArrQualityProfile { Id = 2, Name = "HD-1080p", CutoffFormatScore = 100 };
        yield return new ArrQualityProfile { Id = 3, Name = "UHD-2160p", CutoffFormatScore = 200 };
    }

    private static async Task StreamJsonArrayAsync<T>(HttpContext ctx, IAsyncEnumerable<T> source)
    {
        ctx.Response.ContentType = "application/json";
        await JsonSerializer.SerializeAsync(ctx.Response.Body, source, JsonOptions, ctx.RequestAborted);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
