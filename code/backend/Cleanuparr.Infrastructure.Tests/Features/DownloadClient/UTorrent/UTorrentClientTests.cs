using Cleanuparr.Domain.Entities.UTorrent.Request;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;
using Cleanuparr.Persistence.Models.Configuration;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.UTorrent;

public class UTorrentClientTests
{
    private readonly IUTorrentAuthenticator _authenticator = Substitute.For<IUTorrentAuthenticator>();
    private readonly IUTorrentHttpService _httpService = Substitute.For<IUTorrentHttpService>();
    private readonly UTorrentClient _client;

    public UTorrentClientTests()
    {
        _authenticator.GetValidTokenAsync().Returns("csrf-token");
        _authenticator.GetValidGuidCookieAsync().Returns("guid-cookie");

        DownloadClientConfig config = new()
        {
            Name = "utorrent",
            TypeName = DownloadClientTypeName.uTorrent,
            Type = DownloadClientType.Torrent,
            Host = new Uri("http://localhost:8080"),
        };

        _client = new UTorrentClient(
            config,
            _authenticator,
            _httpService,
            Substitute.For<IUTorrentResponseParser>(),
            Substitute.For<ILogger<UTorrentClient>>());
    }

    [Fact]
    public async Task StopTorrentsAsync_SendsOneStopRequestPerHash()
    {
        _httpService.SendRawRequestAsync(Arg.Any<UTorrentRequest>(), "guid-cookie").Returns("{}");

        await _client.StopTorrentsAsync(["HASH1", "HASH2"]);

        await _httpService.Received(1).SendRawRequestAsync(
            Arg.Is<UTorrentRequest>(r =>
                r.Action == "action=stop" && r.Token == "csrf-token" && HasHash(r, "HASH1")),
            "guid-cookie");
        await _httpService.Received(1).SendRawRequestAsync(
            Arg.Is<UTorrentRequest>(r =>
                r.Action == "action=stop" && HasHash(r, "HASH2")),
            "guid-cookie");
    }

    [Fact]
    public async Task StopTorrentsAsync_WhenTheClientFails_ThrowsUTorrentException()
    {
        _httpService.SendRawRequestAsync(Arg.Any<UTorrentRequest>(), Arg.Any<string>())
            .ThrowsAsync(new HttpRequestException("connection refused"));

        UTorrentException ex = await Should.ThrowAsync<UTorrentException>(
            () => _client.StopTorrentsAsync(["HASH1"]));

        ex.Message.ShouldContain("Failed to stop torrents");
    }

    [Fact]
    public async Task StartTorrentsAsync_SendsOneStartRequestPerHash()
    {
        _httpService.SendRawRequestAsync(Arg.Any<UTorrentRequest>(), "guid-cookie").Returns("{}");

        await _client.StartTorrentsAsync(["HASH1", "HASH2"]);

        await _httpService.Received(1).SendRawRequestAsync(
            Arg.Is<UTorrentRequest>(r =>
                r.Action == "action=start" && r.Token == "csrf-token" && HasHash(r, "HASH1")),
            "guid-cookie");
        await _httpService.Received(1).SendRawRequestAsync(
            Arg.Is<UTorrentRequest>(r =>
                r.Action == "action=start" && HasHash(r, "HASH2")),
            "guid-cookie");
    }

    [Fact]
    public async Task StartTorrentsAsync_WhenTheClientFails_ThrowsUTorrentException()
    {
        _httpService.SendRawRequestAsync(Arg.Any<UTorrentRequest>(), Arg.Any<string>())
            .ThrowsAsync(new HttpRequestException("connection refused"));

        UTorrentException ex = await Should.ThrowAsync<UTorrentException>(
            () => _client.StartTorrentsAsync(["HASH1"]));

        ex.Message.ShouldContain("Failed to start torrents");
    }

    [Fact]
    public async Task TestConnectionAsync_SendsOneRequestWithoutAnAction()
    {
        _httpService.SendRawRequestAsync(Arg.Any<UTorrentRequest>(), "guid-cookie").Returns("{\"build\":30470}");

        await _client.TestConnectionAsync();

        await _httpService.Received(1).SendRawRequestAsync(Arg.Any<UTorrentRequest>(), Arg.Any<string>());
        await _httpService.Received(1).SendRawRequestAsync(
            Arg.Is<UTorrentRequest>(r => r.Action == "" && r.Token == "csrf-token" && r.Parameters.Count == 0),
            "guid-cookie");
    }

    [Fact]
    public async Task TestConnectionAsync_WhenTheClientFails_ThrowsUTorrentException()
    {
        _httpService.SendRawRequestAsync(Arg.Any<UTorrentRequest>(), Arg.Any<string>())
            .ThrowsAsync(new HttpRequestException("connection refused"));

        UTorrentException ex = await Should.ThrowAsync<UTorrentException>(() => _client.TestConnectionAsync());

        ex.Message.ShouldContain("connection refused");
    }

    [Fact]
    public async Task TestConnectionAsync_WhenTheReplyIsNotJson_ThrowsUTorrentException()
    {
        _httpService.SendRawRequestAsync(Arg.Any<UTorrentRequest>(), Arg.Any<string>())
            .Returns("<html>login</html>");

        await Should.ThrowAsync<UTorrentException>(() => _client.TestConnectionAsync());
    }

    [Fact]
    public async Task TestConnectionAsync_WhenTheSessionIsStale_LogsInAgain()
    {
        _httpService.SendRawRequestAsync(Arg.Any<UTorrentRequest>(), Arg.Any<string>())
            .Returns(
                _ => throw new UTorrentException("HTTP request failed: BadRequest"),
                _ => "{\"build\":30470}");

        await _client.TestConnectionAsync();

        await _authenticator.Received(1).InvalidateSessionAsync();
        await _httpService.Received(2).SendRawRequestAsync(Arg.Any<UTorrentRequest>(), "guid-cookie");
    }

    private static bool HasHash(UTorrentRequest request, string hash) =>
        request.Parameters.Any(p => p.Name == "hash" && p.Value == hash);
}
