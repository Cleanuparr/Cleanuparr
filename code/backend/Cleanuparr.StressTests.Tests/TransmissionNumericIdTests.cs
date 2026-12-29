using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cleanuparr.Domain.Enums;
using Cleanuparr.StressTests.Generators;
using Cleanuparr.StressTests.Mock;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class TransmissionNumericIdTests
{
    [Fact]
    public async Task Numeric_ids_match_torrent_index_plus_one_not_list_position()
    {
        QueueDataGenerator queue = new(42, 8, isSonarr: true, 100, 5);
        TorrentDataGenerator generator = new(42, 8, 2, 0.25, queue, offset: 3, count: 3);
        List<TorrentData> torrents = generator.GenerateTorrents().ToList();
        await using MockArrServer server = await MockArrServer.StartClientAsync(generator, DownloadClientTypeName.Transmission, 0);
        using HttpClient http = new() { BaseAddress = server.BaseAddress };
        http.DefaultRequestHeaders.Add("X-Transmission-Session-Id", "stress-transmission-session");

        string arrayNumber = await RequestAsync(http, "{\"method\":\"torrent-get\",\"arguments\":{\"ids\":[4],\"fields\":[\"hashString\",\"id\"]}}");
        string arrayString = await RequestAsync(http, "{\"method\":\"torrent-get\",\"arguments\":{\"ids\":[\"5\"],\"fields\":[\"hashString\",\"id\"]}}");
        string single = await RequestAsync(http, "{\"method\":\"torrent-get\",\"arguments\":{\"ids\":\"6\",\"fields\":[\"hashString\",\"id\"]}}");
        string unknown = await RequestAsync(http, "{\"method\":\"torrent-get\",\"arguments\":{\"ids\":[1],\"fields\":[\"hashString\",\"id\"]}}");

        SingleHash(arrayNumber).ShouldBe(torrents[0].Hash);
        SingleId(arrayNumber).ShouldBe(4);
        SingleHash(arrayString).ShouldBe(torrents[1].Hash);
        SingleId(arrayString).ShouldBe(5);
        SingleHash(single).ShouldBe(torrents[2].Hash);
        SingleId(single).ShouldBe(6);
        HashCount(unknown).ShouldBe(0);
    }

    private static async Task<string> RequestAsync(HttpClient http, string body)
    {
        using StringContent content = new(body, Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await http.PostAsync("/rpc", content);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    private static string SingleHash(string response)
    {
        using JsonDocument document = JsonDocument.Parse(response);
        return document.RootElement.GetProperty("arguments").GetProperty("torrents")[0].GetProperty("hashString").GetString()!;
    }

    private static long SingleId(string response)
    {
        using JsonDocument document = JsonDocument.Parse(response);
        return document.RootElement.GetProperty("arguments").GetProperty("torrents")[0].GetProperty("id").GetInt64();
    }

    private static int HashCount(string response)
    {
        using JsonDocument document = JsonDocument.Parse(response);
        return document.RootElement.GetProperty("arguments").GetProperty("torrents").GetArrayLength();
    }
}
