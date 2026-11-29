using System.Net;
using System.Text;
using System.Text.Json;
using Cleanuparr.Infrastructure.Transmission.Tests.TestHelpers;
using Shouldly;
using Transmission.API.RPC;
using Transmission.API.RPC.Entity;

namespace Cleanuparr.Infrastructure.Transmission.Tests;

public class TransmissionClientSessionTests
{
    [Fact]
    public async Task GetSessionInformationAsync_Transmission406Payload_DeserializesNumericFreeSpace()
    {
        FakeHttpMessageHandler handler = new();
        handler.SetupResponse(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(Fixtures.Read("session-get-4.0.6.json"), Encoding.UTF8, "application/json")
        });
        Client client = new(new HttpClient(handler), "http://localhost:9091/transmission/rpc", sessionID: "session");

        SessionInfo? session = await client.GetSessionInformationAsync();

        session.ShouldNotBeNull();
#pragma warning disable CS0618
        session.DownloadDirectoryFreeSpace.ShouldBe(-1);
#pragma warning restore CS0618
        session.AlternativeSpeedEnabled.ShouldBe(false);
        session.SeedRatioLimit.ShouldBe(2);
        session.Units.ShouldNotBeNull();
    }

    [Fact]
    public async Task GetSessionInformationAsync_Transmission410Beta2Payload_ReadsFloatSpeedLimits()
    {
        RpcTestClient rpc = new();
        rpc.Handler.SetupResponse(_ => RpcTestClient.Json(HttpStatusCode.OK, Fixtures.Read("session-get-4.1.0-beta.2.json")));

        SessionInfo? session = await rpc.Client.GetSessionInformationAsync();

        session.ShouldNotBeNull();
        session.SpeedLimitDown.ShouldBe(100);
        session.SpeedLimitUp.ShouldBe(100);
        session.SeedRatioLimit.ShouldBe(2);
        session.Version.ShouldContain("4.1.0-beta.2");
    }

    [Fact]
    public async Task GetSessionInformationAsync_SpeedLimitOutOfLongRange_Throws()
    {
        RpcTestClient rpc = new("""{"speed-limit-down":1e30}""");

        await Should.ThrowAsync<JsonException>(() => rpc.Client.GetSessionInformationAsync());
    }

    [Fact]
    public async Task BandwidthGroupGetAsync_FloatSpeedLimits_ReadsAsIntegers()
    {
        RpcTestClient rpc = new("""{"group":[{"honorsSessionLimits":true,"name":"g1","speed-limit-down":300.0,"speed-limit-down-enabled":true,"speed-limit-up":0.0,"speed-limit-up-enabled":false}]}""");

        BandwidthGroup[]? groups = await rpc.Client.BandwidthGroupGetAsync();

        BandwidthGroup group = groups!.Single();
        group.SpeedLimitDown.ShouldBe(300);
        group.SpeedLimitUp.ShouldBe(0);
    }
}
