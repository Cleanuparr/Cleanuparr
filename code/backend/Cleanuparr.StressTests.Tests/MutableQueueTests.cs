using System.Net.Http.Json;
using System.Text.Json;
using Cleanuparr.Domain.Entities.Arr.Queue;
using Cleanuparr.Domain.Enums;
using Cleanuparr.StressTests.Generators;
using Cleanuparr.StressTests.Mock;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class MutableQueueTests
{
    [Fact]
    public async Task Deleted_queue_records_are_removed_before_paging_and_total_shrinks()
    {
        QueueDataGenerator queue = new(42, 10, isSonarr: true, 100, 5);
        SonarrDataGenerator sonarr = new(42, 2);
        RadarrDataGenerator radarr = new(42, 2);
        EpisodeDataGenerator episodes = new(42, 2, 2);
        QueueDataGenerator empty = new(42, 0, isSonarr: true, 0, 0);
        QueueDataGenerator torrentQueue = new(42, 1, isSonarr: true, 100, 5);
        TorrentDataGenerator torrents = new(42, 1, 1, 0.25, torrentQueue);
        await using MockArrServer server = await MockArrServer.StartAsync(
            sonarr,
            radarr,
            episodes,
            queue,
            empty,
            torrents,
            mutable: true);
        using HttpClient http = new() { BaseAddress = server.BaseAddress };

        using HttpResponseMessage delete = await http.DeleteAsync("/api/v3/queue/2");
        delete.EnsureSuccessStatusCode();

        JsonElement page1 = await GetPageAsync(http, "/api/v3/queue?page=1&pageSize=3");
        page1.GetProperty("totalRecords").GetInt64().ShouldBe(9);
        List<long> ids = page1.GetProperty("records").EnumerateArray()
            .Select(record => record.GetProperty("id").GetInt64())
            .ToList();
        ids.ShouldBe([1, 3, 4]);

        JsonElement page3 = await GetPageAsync(http, "/api/v3/queue?page=3&pageSize=3");
        ids = page3.GetProperty("records").EnumerateArray()
            .Select(record => record.GetProperty("id").GetInt64())
            .ToList();
        ids.ShouldBe([8, 9, 10]);

        using HttpResponseMessage deleteLater = await http.DeleteAsync("/api/v3/queue/7");
        deleteLater.EnsureSuccessStatusCode();
        JsonElement afterSecondDelete = await GetPageAsync(http, "/api/v3/queue?page=1&pageSize=3");
        afterSecondDelete.GetProperty("totalRecords").GetInt64().ShouldBe(8);
        afterSecondDelete.GetProperty("records").EnumerateArray()
            .Select(record => record.GetProperty("id").GetInt64())
            .ShouldBe([1, 3, 4]);
    }

    [Fact]
    public async Task Each_instance_serves_its_own_part_of_the_queue()
    {
        QueueDataGenerator secondPart = new(42, 10, isSonarr: true, 100, 5, offset: 5, count: 5);
        QueueDataGenerator empty = new(42, 0, isSonarr: false, 0, 0);
        await using MockArrServer server = await MockArrServer.StartAsync(
            new SonarrDataGenerator(42, 2),
            new RadarrDataGenerator(42, 2),
            new EpisodeDataGenerator(42, 2, 2),
            secondPart,
            empty,
            new TorrentDataGenerator(42, 1, 1, 0.25, secondPart),
            mutable: true);
        using HttpClient http = new() { BaseAddress = server.BaseAddress };

        JsonElement before = await GetPageAsync(http, "/api/v3/queue?page=1&pageSize=20");
        ReadIds(before).ShouldBe([6, 7, 8, 9, 10]);

        using HttpResponseMessage delete = await http.DeleteAsync("/api/v3/queue/7");
        delete.EnsureSuccessStatusCode();

        JsonElement after = await GetPageAsync(http, "/api/v3/queue?page=1&pageSize=20");
        ReadIds(after).ShouldBe([6, 8, 9, 10]);
    }

    private static List<long> ReadIds(JsonElement page)
    {
        return page.GetProperty("records").EnumerateArray()
            .Select(record => record.GetProperty("id").GetInt64())
            .ToList();
    }

    private static async Task<JsonElement> GetPageAsync(HttpClient http, string path)
    {
        using JsonDocument document = await http.GetFromJsonAsync<JsonDocument>(path)
            ?? throw new InvalidOperationException("missing queue response");
        return document.RootElement.Clone();
    }
}
