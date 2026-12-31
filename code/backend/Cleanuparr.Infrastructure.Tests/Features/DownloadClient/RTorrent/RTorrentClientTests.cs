using System.Net;
using System.Xml.Linq;
using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Cleanuparr.Infrastructure.Http.DynamicHttpClientSystem;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class RTorrentClientTests
{
    private static (RTorrentClient client, FakeHttpMessageHandler handler) CreateClient(
        string responseXml,
        HttpAuthType httpAuthType = HttpAuthType.Basic,
        string? username = null,
        string? password = null)
    {
        FakeHttpMessageHandler handler = new();
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(responseXml)
        }));

        DownloadClientConfig config = new()
        {
            Name = "rtorrent",
            TypeName = DownloadClientTypeName.rTorrent,
            Type = DownloadClientType.Torrent,
            Host = new Uri("http://localhost:8080"),
            HttpAuthType = httpAuthType,
            Username = username,
            Password = password,
        };

        return (new RTorrentClient(config, new HttpClient(handler)), handler);
    }

    [Fact]
    public async Task StopTorrentAsync_CallsDStopWithTheHash()
    {
        const string response = """
            <?xml version="1.0" encoding="UTF-8"?>
            <methodResponse><params><param><value><i4>0</i4></value></param></params></methodResponse>
            """;
        (RTorrentClient client, FakeHttpMessageHandler handler) = CreateClient(response);

        await client.StopTorrentAsync("HASH123");

        XDocument body = XDocument.Parse(handler.CapturedRequestBodies[0]!);
        body.Root!.Element("methodName")!.Value.ShouldBe("d.stop");
        body.Descendants("string").Single().Value.ShouldBe("HASH123");
    }

    [Fact]
    public async Task StopTorrentAsync_WhenRTorrentFaults_Throws()
    {
        const string response = """
            <?xml version="1.0" encoding="UTF-8"?>
            <methodResponse><fault><value><struct>
              <member><name>faultCode</name><value><i4>-501</i4></value></member>
              <member><name>faultString</name><value><string>Could not find info-hash.</string></value></member>
            </struct></value></fault></methodResponse>
            """;
        (RTorrentClient client, _) = CreateClient(response);

        await Should.ThrowAsync<Exception>(() => client.StopTorrentAsync("HASH123"));
    }

    private static string TorrentRowsResponse(params string[] cells)
    {
        string values = string.Concat(cells);
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <methodResponse><params><param><value><array><data>
            <value><array><data>{values}</data></array></value>
            </data></array></value></param></params></methodResponse>
            """;
    }

    private static string[] TorrentCells(int isActive = 0, int isMultiFile = 0)
    {
        return
        [
            "<value><string>HASH1</string></value>",
            "<value><string>Torrent 1</string></value>",
            "<value><i8>1</i8></value>",
            "<value><i8>1000</i8></value>",
            "<value><i8>500</i8></value>",
            "<value><i8>0</i8></value>",
            "<value><i8>0</i8></value>",
            "<value><i8>1</i8></value>",
            "<value><i8>0</i8></value>",
            "<value><i8>0</i8></value>",
            "<value><string>tv</string></value>",
            "<value><string>/downloads/Torrent 1</string></value>",
            "<value><string>/downloads</string></value>",
            $"<value><i8>{isActive}</i8></value>",
            $"<value><i8>{isMultiFile}</i8></value>",
        ];
    }

    private static string MulticallResponse(params string[] cells)
    {
        string results = string.Concat(cells.Select(cell => $"<value><array><data>{cell}</data></array></value>"));
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <methodResponse><params><param><value><array><data>
            {results}
            </data></array></value></param></params></methodResponse>
            """;
    }

    private static string FaultCell(string faultString)
    {
        return $"""
            <value><struct>
              <member><name>faultCode</name><value><i4>-501</i4></value></member>
              <member><name>faultString</name><value><string>{faultString}</string></value></member>
            </struct></value>
            """;
    }

    private static string MulticallEntriesResponse(params string[] entries)
    {
        string results = string.Concat(entries);
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <methodResponse><params><param><value><array><data>
            {results}
            </data></array></value></param></params></methodResponse>
            """;
    }

    private const string TopLevelFaultResponse = """
        <?xml version="1.0" encoding="UTF-8"?>
        <methodResponse><fault><value><struct>
          <member><name>faultCode</name><value><i4>-501</i4></value></member>
          <member><name>faultString</name><value><string>Method system.multicall not defined</string></value></member>
        </struct></value></fault></methodResponse>
        """;

    private static string SingleResponse(string valueXml)
    {
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <methodResponse><params><param><value>{valueXml}</value></param></params></methodResponse>
            """;
    }

    private static readonly Dictionary<string, string> SingleValues = new()
    {
        ["d.hash"] = "<string>HASH1</string>",
        ["d.name"] = "<string>Torrent 1</string>",
        ["d.is_private"] = "<i8>1</i8>",
        ["d.size_bytes"] = "<i8>1000</i8>",
        ["d.completed_bytes"] = "<i8>500</i8>",
        ["d.down.rate"] = "<i8>0</i8>",
        ["d.ratio"] = "<i8>0</i8>",
        ["d.state"] = "<i8>1</i8>",
        ["d.complete"] = "<i8>0</i8>",
        ["d.timestamp.finished"] = "<i8>0</i8>",
        ["d.custom1"] = "<string>tv</string>",
        ["d.base_path"] = "<string>/downloads/Torrent 1</string>",
        ["d.directory"] = "<string>/downloads</string>",
        ["d.is_active"] = "<i8>0</i8>",
        ["d.is_multi_file"] = "<i8>0</i8>",
    };

    [Fact]
    public async Task GetTorrentAsync_SendsOneMulticallRequestAndParsesAllValues()
    {
        (RTorrentClient client, FakeHttpMessageHandler handler) = CreateClient(MulticallResponse(TorrentCells()));

        RTorrentTorrent? torrent = await client.GetTorrentAsync("HASH1");

        handler.CapturedRequests.Count.ShouldBe(1);
        XDocument body = XDocument.Parse(handler.CapturedRequestBodies[0]!);
        body.Root!.Element("methodName")!.Value.ShouldBe("system.multicall");
        body.Descendants("struct").Count().ShouldBe(15);
        torrent.ShouldNotBeNull();
        torrent.Hash.ShouldBe("HASH1");
        torrent.Name.ShouldBe("Torrent 1");
        torrent.IsPrivate.ShouldBe(1);
        torrent.SizeBytes.ShouldBe(1000);
        torrent.CompletedBytes.ShouldBe(500);
        torrent.DownRate.ShouldBe(0);
        torrent.Ratio.ShouldBe(0);
        torrent.State.ShouldBe(1);
        torrent.Complete.ShouldBe(0);
        torrent.TimestampFinished.ShouldBe(0);
        torrent.Label.ShouldBe("tv");
        torrent.BasePath.ShouldBe("/downloads/Torrent 1");
        torrent.Directory.ShouldBe("/downloads");
        torrent.IsActive.ShouldBe(0);
        torrent.IsMultiFile.ShouldBe(0);
    }

    [Fact]
    public async Task GetTorrentAsync_WhenMulticallReturnsFaultsForEveryEntry_ReturnsNullWithoutFallback()
    {
        string[] faults = Enumerable.Repeat(FaultCell("Could not find info-hash."), 15).ToArray();
        (RTorrentClient client, FakeHttpMessageHandler handler) = CreateClient(MulticallEntriesResponse(faults));

        RTorrentTorrent? first = await client.GetTorrentAsync("MISSING");
        RTorrentTorrent? second = await client.GetTorrentAsync("MISSING");

        first.ShouldBeNull();
        second.ShouldBeNull();
        handler.CapturedRequests.Count.ShouldBe(2);
        handler.CapturedRequestBodies.ShouldAllBe(b => b!.Contains("system.multicall"));
    }

    [Theory]
    [InlineData(14)]
    [InlineData(16)]
    public async Task GetTorrentAsync_WhenMulticallReturnsWrongNumberOfEntries_ReturnsNull(int count)
    {
        string[] cells = Enumerable.Repeat(TorrentCells(), count).SelectMany(c => c).Take(count).ToArray();
        (RTorrentClient client, FakeHttpMessageHandler handler) = CreateClient(MulticallResponse(cells));

        RTorrentTorrent? torrent = await client.GetTorrentAsync("HASH1");

        torrent.ShouldBeNull();
        handler.CapturedRequests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task GetTorrentAsync_WhenMulticallFaults_FallsBackAndTriesAgainNextTime()
    {
        (RTorrentClient client, FakeHttpMessageHandler handler) = CreateClient("");
        handler.SetupResponse(async (request, cancellationToken) =>
        {
            string body = await request.Content!.ReadAsStringAsync(cancellationToken);
            if (body.Contains("<methodName>system.multicall</methodName>"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(TopLevelFaultResponse)
                };
            }

            string method = XDocument.Parse(body).Root!.Element("methodName")!.Value;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(SingleResponse(SingleValues[method]))
            };
        });

        RTorrentTorrent? first = await client.GetTorrentAsync("HASH1");

        first.ShouldNotBeNull();
        first.Name.ShouldBe("Torrent 1");
        handler.CapturedRequests.Count.ShouldBe(16);
        handler.CapturedRequestBodies[0]!.ShouldContain("system.multicall");

        RTorrentTorrent? second = await client.GetTorrentAsync("HASH1");

        second.ShouldNotBeNull();
        handler.CapturedRequests.Count.ShouldBe(32);
        handler.CapturedRequestBodies[16]!.ShouldContain("system.multicall");
    }

    [Fact]
    public async Task GetTorrentAsync_WhenMulticallIsRefusedOverHttp_FallsBackAndTriesAgainNextTime()
    {
        (RTorrentClient client, FakeHttpMessageHandler handler) = CreateClient("");
        handler.SetupResponse(async (request, cancellationToken) =>
        {
            string body = await request.Content!.ReadAsStringAsync(cancellationToken);
            string method = XDocument.Parse(body).Root!.Element("methodName")!.Value;
            if (method == "system.multicall")
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(SingleResponse(SingleValues[method]))
            };
        });

        RTorrentTorrent? first = await client.GetTorrentAsync("HASH1");
        RTorrentTorrent? second = await client.GetTorrentAsync("HASH1");

        first.ShouldNotBeNull();
        second.ShouldNotBeNull();
        handler.CapturedRequests.Count.ShouldBe(32);
    }

    [Theory]
    [InlineData("<string>no array</string>")]
    [InlineData("<array></array>")]
    public async Task GetTorrentAsync_WhenMulticallReplyHoldsNoResults_ReturnsNull(string valueXml)
    {
        (RTorrentClient client, FakeHttpMessageHandler handler) = CreateClient(SingleResponse(valueXml));

        RTorrentTorrent? torrent = await client.GetTorrentAsync("HASH1");

        torrent.ShouldBeNull();
        handler.CapturedRequests.Count.ShouldBe(1);
    }

    [Theory]
    [InlineData("<value><string>bare</string></value>")]
    [InlineData("<value><array></array></value>")]
    [InlineData("<value><array><data></data></array></value>")]
    [InlineData("<value><struct></struct></value>")]
    public async Task GetTorrentAsync_WhenOneMulticallEntryIsMalformed_ReturnsNull(string entry)
    {
        string[] entries = TorrentCells()
            .Select(cell => $"<value><array><data>{cell}</data></array></value>")
            .ToArray();
        entries[^1] = entry;
        (RTorrentClient client, FakeHttpMessageHandler handler) = CreateClient(MulticallEntriesResponse(entries));

        RTorrentTorrent? torrent = await client.GetTorrentAsync("HASH1");

        torrent.ShouldBeNull();
        handler.CapturedRequests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task GetTorrentAsync_WhenConnectionFails_ReturnsNullWithoutFallback()
    {
        (RTorrentClient client, FakeHttpMessageHandler handler) = CreateClient("");
        handler.SetupThrow(new HttpRequestException("connection refused"));

        RTorrentTorrent? torrent = await client.GetTorrentAsync("HASH1");

        torrent.ShouldBeNull();
        handler.CapturedRequests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task GetTorrentAsync_WhenBodyStalls_ReturnsNullWithoutFallback()
    {
        (RTorrentClient client, FakeHttpMessageHandler handler) = CreateClient("");
        StalledResponse stalled = new(TimeSpan.FromSeconds(5));
        handler.SetupResponse((_, _) => Task.FromResult(stalled.CreateResponse()));

        Task<RTorrentTorrent?> request = client.GetTorrentAsync("HASH1");
        await stalled.TimeoutAsync();

        (await request.WaitAsync(TimeSpan.FromSeconds(30))).ShouldBeNull();
        handler.CapturedRequests.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task GetTorrentFilesAsync_ParsesEveryFile()
    {
        (RTorrentClient client, _) = CreateClient(
            "<methodResponse><params><param><value><array><data>"
            + "<value><array><data><value><string>a/video.mkv</string></value><value><i8>1000</i8></value><value><i8>0</i8></value><value><i8>3</i8></value><value><i8>4</i8></value></data></array></value>"
            + "<value><array><data><value><string>a/info.nfo</string></value><value><i8>20</i8></value><value><i8>2</i8></value><value><i8>1</i8></value><value><i8>1</i8></value></data></array></value>"
            + "</data></array></value></param></params></methodResponse>");

        List<RTorrentFile>? files = await client.GetTorrentFilesAsync("HASH");

        files.ShouldBe(
        [
            new RTorrentFile { Index = 0, Path = "a/video.mkv", SizeBytes = 1000, Priority = 0, CompletedChunks = 3, SizeChunks = 4 },
            new RTorrentFile { Index = 1, Path = "a/info.nfo", SizeBytes = 20, Priority = 2, CompletedChunks = 1, SizeChunks = 1 }
        ]);
    }

    [Fact]
    public async Task GetTrackersAsync_ParsesUrlsAndSkipsEmptyOnes()
    {
        (RTorrentClient client, _) = CreateClient(
            "<methodResponse><params><param><value><array><data>"
            + "<value><array><data><value><string>http://one.example/announce</string></value></data></array></value>"
            + "<value><array><data><value><string></string></value></data></array></value>"
            + "<value><array><data><value><string>udp://two.example:80</string></value></data></array></value>"
            + "</data></array></value></param></params></methodResponse>");

        List<string>? trackers = await client.GetTrackersAsync("HASH");

        trackers.ShouldBe(["http://one.example/announce", "udp://two.example:80"]);
    }

    [Theory]
    [InlineData("Could not find info-hash.")]
    [InlineData("Could not find torrent.")]
    public async Task GetTorrentFilesAsync_WhenTorrentMissing_ReturnsNull(string fault)
    {
        string response = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <methodResponse><fault><value><struct>
              <member><name>faultCode</name><value><i4>-501</i4></value></member>
              <member><name>faultString</name><value><string>{fault}</string></value></member>
            </struct></value></fault></methodResponse>
            """;
        (RTorrentClient client, FakeHttpMessageHandler handler) = CreateClient(response);

        List<RTorrentFile>? files = await client.GetTorrentFilesAsync("MISSING");

        files.ShouldBeNull();
        handler.CapturedRequests.Count.ShouldBe(1);
    }

    [Theory]
    [InlineData("Could not find info-hash.")]
    [InlineData("Could not find torrent.")]
    public async Task GetTrackersAsync_WhenTorrentMissing_ReturnsNull(string fault)
    {
        string response = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <methodResponse><fault><value><struct>
              <member><name>faultCode</name><value><i4>-501</i4></value></member>
              <member><name>faultString</name><value><string>{fault}</string></value></member>
            </struct></value></fault></methodResponse>
            """;
        (RTorrentClient client, FakeHttpMessageHandler handler) = CreateClient(response);

        List<string>? trackers = await client.GetTrackersAsync("MISSING");

        trackers.ShouldBeNull();
        handler.CapturedRequests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task GetTorrentFilesAsync_WhenOtherFault_Throws()
    {
        const string response = """
            <?xml version="1.0" encoding="UTF-8"?>
            <methodResponse><fault><value><struct>
              <member><name>faultCode</name><value><i4>-501</i4></value></member>
              <member><name>faultString</name><value><string>Internal error</string></value></member>
            </struct></value></fault></methodResponse>
            """;
        (RTorrentClient client, _) = CreateClient(response);

        await Should.ThrowAsync<RTorrentClientException>(() => client.GetTorrentFilesAsync("HASH1"));
    }

    [Fact]
    public async Task GetAllTorrentsAsync_RequestsIsActive()
    {
        (RTorrentClient client, FakeHttpMessageHandler handler) = CreateClient(TorrentRowsResponse(TorrentCells()));

        await client.GetAllTorrentsAsync();

        handler.CapturedRequestBodies[0]!.ShouldContain("d.is_active=");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task GetAllTorrentsAsync_ParsesIsActive(int isActive)
    {
        (RTorrentClient client, _) = CreateClient(TorrentRowsResponse(TorrentCells(isActive: isActive)));

        List<RTorrentTorrent> torrents = await client.GetAllTorrentsAsync();

        torrents.Single().IsActive.ShouldBe(isActive);
    }

    [Fact]
    public async Task GetAllTorrentsAsync_RequestsIsMultiFile()
    {
        (RTorrentClient client, FakeHttpMessageHandler handler) = CreateClient(TorrentRowsResponse(TorrentCells()));

        await client.GetAllTorrentsAsync();

        handler.CapturedRequestBodies[0]!.ShouldContain("d.is_multi_file=");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task GetAllTorrentsAsync_ParsesIsMultiFile(int isMultiFile)
    {
        (RTorrentClient client, _) = CreateClient(TorrentRowsResponse(TorrentCells(isMultiFile: isMultiFile)));

        List<RTorrentTorrent> torrents = await client.GetAllTorrentsAsync();

        torrents.Single().IsMultiFile.ShouldBe(isMultiFile);
    }

    [Fact]
    public async Task GetAllTorrentsAsync_WhenRowLacksIsMultiFile_Throws()
    {
        (RTorrentClient client, _) = CreateClient(TorrentRowsResponse(TorrentCells()[..^1]));

        await Should.ThrowAsync<RTorrentClientException>(() => client.GetAllTorrentsAsync());
    }

    [Fact]
    public async Task StopTorrentAsync_InBasicMode_SendsBasicHeader()
    {
        const string response = """
            <?xml version="1.0" encoding="UTF-8"?>
            <methodResponse><params><param><value><i4>0</i4></value></param></params></methodResponse>
            """;
        (RTorrentClient client, FakeHttpMessageHandler handler) =
            CreateClient(response, HttpAuthType.Basic, username: "user", password: "pass");

        await client.StopTorrentAsync("HASH123");

        handler.CapturedRequests[0].Headers.Authorization!.Scheme.ShouldBe("Basic");
    }

    [Fact]
    public async Task StopTorrentAsync_InDigestMode_SendsNoManualHeader()
    {
        const string response = """
            <?xml version="1.0" encoding="UTF-8"?>
            <methodResponse><params><param><value><i4>0</i4></value></param></params></methodResponse>
            """;
        (RTorrentClient client, FakeHttpMessageHandler handler) =
            CreateClient(response, HttpAuthType.Digest, username: "user", password: "pass");

        await client.StopTorrentAsync("HASH123");

        handler.CapturedRequests[0].Headers.Authorization.ShouldBeNull();
    }
}
