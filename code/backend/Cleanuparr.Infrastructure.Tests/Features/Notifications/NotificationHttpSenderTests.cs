using System.Net;
using System.Text.Json;
using Cleanuparr.Infrastructure.Features.Notifications;
using Cleanuparr.Infrastructure.Http.DynamicHttpClientSystem;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Notifications;

public sealed class NotificationHttpSenderTests
{
    private static readonly TimeSpan ReadDeadline = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task SendAsync_WhenBodyStalls_ThrowsProviderExceptionWithTheTimeout()
    {
        StalledResponse stalled = new(TimeSpan.FromSeconds(5));
        FakeHttpMessageHandler handler = new();
        handler.SetupResponse((_, _) => Task.FromResult(stalled.CreateResponse()));
        using HttpClient httpClient = new(handler);
        using HttpRequestMessage request = new(HttpMethod.Post, "http://localhost/hook");

        Task send = NotificationHttpSender.SendAsync(
            httpClient,
            request,
            new { Message = "hello" },
            new JsonSerializerOptions(),
            null,
            (message, inner) => new InvalidOperationException(message, inner),
            new Dictionary<int, (string Message, bool IncludeException)>());
        await stalled.TimeoutAsync();

        InvalidOperationException exception =
            await Should.ThrowAsync<InvalidOperationException>(() => send.WaitAsync(ReadDeadline));
        exception.Message.ShouldBe("Unable to send notification");
        exception.InnerException.ShouldBeOfType<ResponseBodyTimeoutException>();
    }
}
