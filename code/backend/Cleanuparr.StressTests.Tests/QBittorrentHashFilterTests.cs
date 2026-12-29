using System.Net.Http.Json;
using System.Text.Json;
using Cleanuparr.Domain.Enums;
using Cleanuparr.StressTests.Generators;
using Cleanuparr.StressTests.Mock;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class QBittorrentHashFilterTests
{
    [Fact]
    public async Task Hashes_lookup_does_not_read_the_whole_torrent_list()
    {
        QueueDataGenerator queue = new(42, 5, isSonarr: true, 100, 5);
        TorrentDataGenerator normal = new(42, 5, 2, 0.25, queue);
        string hash = normal.GenerateTorrent(2).Hash;
        ExplodingTorrentGenerator generator = new(42, 5, 2, 0.25, queue);
        await using MockArrServer server = await MockArrServer.StartClientAsync(generator, DownloadClientTypeName.qBittorrent, 0);
        using HttpClient http = new() { BaseAddress = server.BaseAddress };

        using HttpResponseMessage response = await http.GetAsync($"/api/v2/torrents/info?hashes={hash}");

        response.IsSuccessStatusCode.ShouldBeTrue();
        using JsonDocument document = await response.Content.ReadFromJsonAsync<JsonDocument>()
            ?? throw new InvalidOperationException("missing response");
        JsonElement entry = document.RootElement.EnumerateArray().Single();
        entry.GetProperty("hash").GetString().ShouldBe(hash);
    }

    private sealed class ExplodingTorrentGenerator : TorrentDataGenerator
    {
        public ExplodingTorrentGenerator(int seed, int torrentCount, int filesPerTorrent, double blockedFileShare, QueueDataGenerator queue)
            : base(seed, torrentCount, filesPerTorrent, blockedFileShare, queue)
        {
        }

        public override IEnumerable<TorrentData> GenerateTorrents()
        {
            throw new InvalidOperationException("the whole torrent list must not be generated");
        }
    }
}
