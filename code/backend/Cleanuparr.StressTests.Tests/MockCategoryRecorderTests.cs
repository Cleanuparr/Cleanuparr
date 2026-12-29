using System.Net.Http.Json;
using System.Text.Json;
using Cleanuparr.StressTests.Driver;
using Cleanuparr.StressTests.Generators;
using Cleanuparr.StressTests.Mock;
using QBittorrent.Client;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class MockCategoryRecorderTests
{
    [Fact]
    public async Task Recorded_category_changes_are_returned_by_the_mock_admin_endpoint()
    {
        QueueDataGenerator queue = new(42, 10, true, 100, 5);
        TorrentDataGenerator generator = new(42, 10, 4, 0.25, queue);
        List<TorrentData> torrents = generator.GenerateTorrents().ToList();
        MockCategoryRecorder recorder = new();
        await using MockArrServer server = await MockArrServer.StartClientAsync(
            generator,
            Cleanuparr.Domain.Enums.DownloadClientTypeName.qBittorrent,
            0,
            recorder);
        using HttpClient http = new() { BaseAddress = server.BaseAddress };

        using HttpResponseMessage response = await http.PostAsync(
            "/api/v2/torrents/setCategory",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["hashes"] = $"{torrents[0].Hash}|{torrents[1].Hash}",
                ["category"] = "cleanuparr-unlinked",
            }));
        response.EnsureSuccessStatusCode();

        MockAdminClient admin = new(http);
        IReadOnlyList<CategoryChange> changes = await admin.GetCategoryChangesAsync();

        changes.Count.ShouldBe(2);
        changes.Select(change => change.Hash).ShouldBe([torrents[0].Hash, torrents[1].Hash]);
        changes.ShouldAllBe(change => change.Category == "cleanuparr-unlinked" && !change.IsTag);
    }


    [Fact]
    public async Task Real_qbittorrent_client_category_change_is_recorded()
    {
        QueueDataGenerator queue = new(42, 4, true, 100, 5);
        TorrentDataGenerator generator = new(42, 4, 2, 0.25, queue);
        List<TorrentData> torrents = generator.GenerateTorrents().ToList();
        MockCategoryRecorder recorder = new();
        await using MockArrServer server = await MockArrServer.StartClientAsync(
            generator,
            Cleanuparr.Domain.Enums.DownloadClientTypeName.qBittorrent,
            0,
            recorder);
        using HttpClient http = new() { BaseAddress = server.BaseAddress };
        using QBittorrentClient client = new(http, server.BaseAddress);
        await client.LoginAsync("stress", "stress");

        await client.SetTorrentCategoryAsync([torrents[0].Hash], "cleanuparr-unlinked");

        CategoryChange change = recorder.Snapshot().ShouldHaveSingleItem();
        change.Hash.ShouldBe(torrents[0].Hash);
        change.Category.ShouldBe("cleanuparr-unlinked");
        change.IsTag.ShouldBeFalse();
    }

    [Fact]
    public async Task Mutable_qbittorrent_mock_applies_category_changes_and_deletions()
    {
        QueueDataGenerator queue = new(42, 5, true, 100, 5);
        TorrentDataGenerator generator = new(42, 5, 2, 0.25, queue);
        List<TorrentData> torrents = generator.GenerateTorrents().ToList();
        await using MockArrServer server = await MockArrServer.StartClientAsync(
            generator,
            Cleanuparr.Domain.Enums.DownloadClientTypeName.qBittorrent,
            0,
            new MockCategoryRecorder(),
            mutable: true);
        using HttpClient http = new() { BaseAddress = server.BaseAddress };

        using HttpResponseMessage categoryResponse = await http.PostAsync(
            "/api/v2/torrents/setCategory",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["hashes"] = torrents[0].Hash,
                ["category"] = "cleanuparr-unlinked",
            }));
        categoryResponse.EnsureSuccessStatusCode();
        using HttpResponseMessage deleteResponse = await http.PostAsync(
            "/api/v2/torrents/delete",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["hashes"] = torrents[1].Hash,
            }));
        deleteResponse.EnsureSuccessStatusCode();

        using JsonDocument document = await http.GetFromJsonAsync<JsonDocument>("/api/v2/torrents/info")
            ?? throw new InvalidOperationException("missing torrent list");
        List<JsonElement> entries = document.RootElement.EnumerateArray().ToList();
        entries.Count.ShouldBe(4);
        entries.ShouldNotContain(entry => entry.GetProperty("hash").GetString() == torrents[1].Hash);
        JsonElement changed = entries.Single(entry => entry.GetProperty("hash").GetString() == torrents[0].Hash);
        changed.GetProperty("category").GetString().ShouldBe("cleanuparr-unlinked");
    }
}
