using System.Net;
using Cleanuparr.Domain.Entities.Sabnzbd;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.DownloadClient.Sabnzbd;
using Cleanuparr.Infrastructure.Http.DynamicHttpClientSystem;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient;

public class SabnzbdClientTests
{
    private static (SabnzbdClient client, FakeHttpMessageHandler handler) CreateClient(string apiKey = "test-api-key")
    {
        FakeHttpMessageHandler handler = new();
        DownloadClientConfig config = new()
        {
            Name = "sabnzbd",
            TypeName = DownloadClientTypeName.Sabnzbd,
            Type = DownloadClientType.Usenet,
            Host = new Uri("http://localhost:8080"),
            ApiKey = apiKey,
        };

        return (new SabnzbdClient(config, new HttpClient(handler)), handler);
    }

    [Fact]
    public async Task ValidateApiKeyAsync_AcceptedKey_RequestsQueueMode()
    {
        (SabnzbdClient client, FakeHttpMessageHandler handler) = CreateClient();
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"queue":{"slots":[]}}""")
        }));

        await client.ValidateApiKeyAsync();

        handler.CapturedRequests[0].RequestUri!.Query.ShouldContain("mode=queue");
    }

    [Fact]
    public async Task ValidateApiKeyAsync_RejectedKey_ThrowsWithSabnzbdsErrorText()
    {
        (SabnzbdClient client, FakeHttpMessageHandler handler) = CreateClient();
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("API Key Incorrect")
        }));

        SabnzbdClientException exception = await Should.ThrowAsync<SabnzbdClientException>(() => client.ValidateApiKeyAsync());

        exception.Message.ShouldContain("API Key Incorrect");
    }

    [Fact]
    public async Task GetQueueAsync_StatusFalseWithHttp200_ThrowsWithSabnzbdsErrorText()
    {
        (SabnzbdClient client, FakeHttpMessageHandler handler) = CreateClient();
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"status":false,"error":"boom"}""")
        }));

        SabnzbdClientException exception = await Should.ThrowAsync<SabnzbdClientException>(() => client.GetQueueAsync());

        exception.Message.ShouldContain("boom");
    }

    [Fact]
    public async Task GetHistoryAsync_StatusFalseWithHttp200_ThrowsWithSabnzbdsErrorText()
    {
        (SabnzbdClient client, FakeHttpMessageHandler handler) = CreateClient();
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"status":false,"error":"boom"}""")
        }));

        SabnzbdClientException exception = await Should.ThrowAsync<SabnzbdClientException>(() => client.GetHistoryAsync());

        exception.Message.ShouldContain("boom");
    }

    [Fact]
    public async Task GetQueueAsync_NormalResponse_ParsesQueue()
    {
        (SabnzbdClient client, FakeHttpMessageHandler handler) = CreateClient();
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"queue":{"slots":[]}}""")
        }));

        SabnzbdQueueData? queue = await client.GetQueueAsync();

        queue.ShouldNotBeNull();
    }

    [Theory]
    [InlineData("""{"queue":{}}""")]
    [InlineData("""{"queue":{"slots":null}}""")]
    public async Task GetQueueAsync_MissingOrNullSlots_ReturnsNullSlots(string body)
    {
        (SabnzbdClient client, FakeHttpMessageHandler handler) = CreateClient();
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body)
        }));

        SabnzbdQueueData? queue = await client.GetQueueAsync();

        queue.ShouldNotBeNull();
        queue.Slots.ShouldBeNull();
    }

    [Fact]
    public async Task GetQueueAsync_EmptySlots_ReturnsEmptySlots()
    {
        (SabnzbdClient client, FakeHttpMessageHandler handler) = CreateClient();
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"queue":{"slots":[]}}""")
        }));

        SabnzbdQueueData? queue = await client.GetQueueAsync();

        queue.ShouldNotBeNull();
        queue.Slots.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("""{"history":{}}""")]
    [InlineData("""{"history":{"slots":null}}""")]
    public async Task GetHistoryAsync_MissingOrNullSlots_ReturnsNullSlots(string body)
    {
        (SabnzbdClient client, FakeHttpMessageHandler handler) = CreateClient();
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body)
        }));

        SabnzbdHistoryData? history = await client.GetHistoryAsync();

        history.ShouldNotBeNull();
        history.Slots.ShouldBeNull();
    }

    [Fact]
    public async Task GetHistoryAsync_EmptySlots_ReturnsEmptySlots()
    {
        (SabnzbdClient client, FakeHttpMessageHandler handler) = CreateClient();
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"history":{"slots":[]}}""")
        }));

        SabnzbdHistoryData? history = await client.GetHistoryAsync();

        history.ShouldNotBeNull();
        history.Slots.ShouldBeEmpty();
    }

    [Fact]
    public async Task DeleteFromQueueAsync_StatusFalse_ThrowsWithSabnzbdsErrorText()
    {
        (SabnzbdClient client, FakeHttpMessageHandler handler) = CreateClient();
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"status":false,"error":"boom"}""")
        }));

        SabnzbdClientException exception = await Should.ThrowAsync<SabnzbdClientException>(() => client.DeleteFromQueueAsync("SABnzbd_nzo_1", false));

        exception.Message.ShouldContain("boom");
    }

    [Fact]
    public async Task DeleteFromQueueAsync_StatusTrue_DoesNotThrow()
    {
        (SabnzbdClient client, FakeHttpMessageHandler handler) = CreateClient();
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"status":true}""")
        }));

        await Should.NotThrowAsync(() => client.DeleteFromQueueAsync("SABnzbd_nzo_1", false));
    }

    [Fact]
    public async Task GetQueueAsync_RequestTimesOut_ThrowsWithModeContext()
    {
        (SabnzbdClient client, FakeHttpMessageHandler handler) = CreateClient();
        handler.SetupThrow(new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout"));

        SabnzbdClientException exception = await Should.ThrowAsync<SabnzbdClientException>(() => client.GetQueueAsync());

        exception.Message.ShouldContain("SABnzbd request failed for mode 'queue'");
    }

    [Fact]
    public async Task GetQueueAsync_WhenBodyStalls_ThrowsSabnzbdClientException()
    {
        (SabnzbdClient client, FakeHttpMessageHandler handler) = CreateClient();
        StalledResponse stalled = new(TimeSpan.FromSeconds(5));
        handler.SetupResponse((_, _) => Task.FromResult(stalled.CreateResponse()));

        Task<SabnzbdQueueData?> request = client.GetQueueAsync();
        await stalled.TimeoutAsync();

        SabnzbdClientException exception = await Should.ThrowAsync<SabnzbdClientException>(
            () => request.WaitAsync(TimeSpan.FromSeconds(30)));
        exception.Message.ShouldContain("SABnzbd request failed for mode 'queue'");
        exception.InnerException.ShouldBeOfType<ResponseBodyTimeoutException>();
    }

    [Fact]
    public async Task ValidateApiKeyAsync_ErrorPageEchoesPlainApiKey_MasksIt()
    {
        (SabnzbdClient client, FakeHttpMessageHandler handler) = CreateClient();
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("proxy error for /api?mode=queue&apikey=test-api-key")
        }));

        SabnzbdClientException exception = await Should.ThrowAsync<SabnzbdClientException>(() => client.ValidateApiKeyAsync());

        exception.Message.ShouldContain("apikey=***");
        exception.Message.ShouldNotContain("test-api-key");
    }

    [Fact]
    public async Task ValidateApiKeyAsync_ErrorPageEchoesEncodedApiKey_MasksIt()
    {
        const string apiKey = "secret+key/1=";
        const string encodedKey = "secret%2Bkey%2F1%3D";
        (SabnzbdClient client, FakeHttpMessageHandler handler) = CreateClient(apiKey);
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent($"proxy error for /api?mode=queue&apikey={encodedKey}")
        }));

        SabnzbdClientException exception = await Should.ThrowAsync<SabnzbdClientException>(() => client.ValidateApiKeyAsync());

        exception.Message.ShouldContain("apikey=***");
        exception.Message.ShouldNotContain(apiKey);
        exception.Message.ShouldNotContain(encodedKey);
    }

    [Fact]
    public async Task GetQueueAsync_ErrorEnvelopeEchoesApiKey_MasksIt()
    {
        (SabnzbdClient client, FakeHttpMessageHandler handler) = CreateClient();
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"status":false,"error":"bad request apikey=test-api-key"}""")
        }));

        SabnzbdClientException exception = await Should.ThrowAsync<SabnzbdClientException>(() => client.GetQueueAsync());

        exception.Message.ShouldContain("apikey=***");
        exception.Message.ShouldNotContain("test-api-key");
    }

    [Fact]
    public async Task GetQueueAsync_InvalidJsonEchoesApiKey_MasksIt()
    {
        (SabnzbdClient client, FakeHttpMessageHandler handler) = CreateClient();
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>proxy error for /api?mode=queue&apikey=test-api-key</html>")
        }));

        SabnzbdClientException exception = await Should.ThrowAsync<SabnzbdClientException>(() => client.GetQueueAsync());

        exception.Message.ShouldContain("apikey=***");
        exception.Message.ShouldNotContain("test-api-key");
    }

    [Fact]
    public async Task ValidateApiKeyAsync_ApiKeyAtTruncationBoundary_IsMaskedBeforeCut()
    {
        const string apiKey = "s3cr3t-key";
        (SabnzbdClient client, FakeHttpMessageHandler handler) = CreateClient(apiKey);
        string body = new string('a', 1998) + apiKey + "tail";
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent(body)
        }));

        SabnzbdClientException exception = await Should.ThrowAsync<SabnzbdClientException>(() => client.ValidateApiKeyAsync());

        exception.Message.ShouldContain("**");
        exception.Message.ShouldNotContain("s3");
    }
}
