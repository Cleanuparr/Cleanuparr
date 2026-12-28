using System.Net;
using Cleanuparr.Domain.Entities.UTorrent.Request;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Http.DynamicHttpClientSystem;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.UTorrent;

public sealed class UTorrentHttpServiceTests
{
    private static (UTorrentHttpService service, FakeHttpMessageHandler handler) CreateService(
        HttpAuthType httpAuthType,
        ILogger<UTorrentHttpService>? logger = null)
    {
        FakeHttpMessageHandler handler = new();
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{}")
        }));

        DownloadClientConfig config = new()
        {
            Name = "utorrent",
            TypeName = DownloadClientTypeName.uTorrent,
            Type = DownloadClientType.Torrent,
            Host = new Uri("http://localhost:8080"),
            HttpAuthType = httpAuthType,
            Username = "user",
            Password = "pass",
        };

        return (new UTorrentHttpService(new HttpClient(handler), config, logger ?? NullLogger<UTorrentHttpService>.Instance), handler);
    }

    [Fact]
    public async Task SendRawRequestAsync_InBasicMode_SendsBasicHeader()
    {
        (UTorrentHttpService service, FakeHttpMessageHandler handler) = CreateService(HttpAuthType.Basic);

        await service.SendRawRequestAsync(new UTorrentRequest { Action = "list" }, "GUID=abc");

        handler.CapturedRequests[0].Headers.Authorization!.Scheme.ShouldBe("Basic");
    }

    [Fact]
    public async Task SendRawRequestAsync_InDigestMode_SendsNoManualHeader()
    {
        (UTorrentHttpService service, FakeHttpMessageHandler handler) = CreateService(HttpAuthType.Digest);

        await service.SendRawRequestAsync(new UTorrentRequest { Action = "list" }, "GUID=abc");

        handler.CapturedRequests[0].Headers.Authorization.ShouldBeNull();
    }

    [Fact]
    public async Task GetTokenAndCookieAsync_InBasicMode_SendsBasicHeader()
    {
        (UTorrentHttpService service, FakeHttpMessageHandler handler) = CreateService(HttpAuthType.Basic);
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<div id='token'>tok</div>"),
            Headers = { { "Set-Cookie", "GUID=abc; path=/" } },
        }));

        await service.GetTokenAndCookieAsync();

        handler.CapturedRequests[0].Headers.Authorization!.Scheme.ShouldBe("Basic");
    }

    [Fact]
    public async Task GetTokenAndCookieAsync_InDigestMode_SendsNoManualHeader()
    {
        (UTorrentHttpService service, FakeHttpMessageHandler handler) = CreateService(HttpAuthType.Digest);
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<div id='token'>tok</div>"),
            Headers = { { "Set-Cookie", "GUID=abc; path=/" } },
        }));

        await service.GetTokenAndCookieAsync();

        handler.CapturedRequests[0].Headers.Authorization.ShouldBeNull();
    }

    [Fact]
    public async Task SendRawRequestAsync_WhenBodyStalls_ThrowsUTorrentException()
    {
        (UTorrentHttpService service, FakeHttpMessageHandler handler) = CreateService(HttpAuthType.Basic);
        StalledResponse stalled = new(TimeSpan.FromSeconds(5));
        handler.SetupResponse((_, _) => Task.FromResult(stalled.CreateResponse()));

        Task<string> send = service.SendRawRequestAsync(new UTorrentRequest { Action = "list" }, "GUID=abc");
        await stalled.TimeoutAsync();

        UTorrentException exception = await Should.ThrowAsync<UTorrentException>(
            () => send.WaitAsync(TimeSpan.FromSeconds(30)));
        exception.Message.ShouldContain("HTTP request failed");
        exception.InnerException.ShouldBeOfType<ResponseBodyTimeoutException>();
    }

    [Fact]
    public async Task GetTokenAndCookieAsync_WhenBodyStalls_ThrowsUTorrentAuthenticationException()
    {
        (UTorrentHttpService service, FakeHttpMessageHandler handler) = CreateService(HttpAuthType.Basic);
        StalledResponse stalled = new(TimeSpan.FromSeconds(5));
        handler.SetupResponse((_, _) => Task.FromResult(stalled.CreateResponse()));

        Task<(string token, string guidCookie)> send = service.GetTokenAndCookieAsync();
        await stalled.TimeoutAsync();

        UTorrentAuthenticationException exception = await Should.ThrowAsync<UTorrentAuthenticationException>(
            () => send.WaitAsync(TimeSpan.FromSeconds(30)));
        exception.Message.ShouldContain("Token retrieval failed");
        exception.InnerException.ShouldBeOfType<ResponseBodyTimeoutException>();
    }

    [Fact]
    public async Task GetTokenAndCookieAsync_UnreadableTokenPage_LogsStatusAndLengthOnly()
    {
        ILogger<UTorrentHttpService> logger = Substitute.For<ILogger<UTorrentHttpService>>();
        (UTorrentHttpService service, FakeHttpMessageHandler handler) = CreateService(HttpAuthType.Basic, logger);
        const string html = "<html><body>unexpected page with token=top-secret-token</body></html>";
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(html),
        }));

        await Should.ThrowAsync<UTorrentAuthenticationException>(() => service.GetTokenAndCookieAsync());

        logger.HasLogContaining(LogLevel.Error, $"response body length {html.Length}").ShouldBeTrue();
        logger.HasLogContaining(LogLevel.Error, "OK").ShouldBeTrue();
        logger.HasNoLogContaining(LogLevel.Error, "top-secret-token").ShouldBeTrue();
        logger.HasNoLogContaining(LogLevel.Error, "<html>").ShouldBeTrue();
    }

    [Fact]
    public async Task GetTokenAndCookieAsync_ErrorPage_LogsStatusAndLengthWithoutBody()
    {
        ILogger<UTorrentHttpService> logger = Substitute.For<ILogger<UTorrentHttpService>>();
        (UTorrentHttpService service, FakeHttpMessageHandler handler) = CreateService(HttpAuthType.Basic, logger);
        const string body = "proxy error page token=top-secret-token";
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)
        {
            Content = new StringContent(body),
        }));

        UTorrentException exception = await Should.ThrowAsync<UTorrentException>(() => service.GetTokenAndCookieAsync());

        logger.HasLogContaining(LogLevel.Error, $"response body length {body.Length}").ShouldBeTrue();
        logger.HasLogContaining(LogLevel.Error, "BadGateway").ShouldBeTrue();
        logger.HasNoLogContaining(LogLevel.Error, "top-secret-token").ShouldBeTrue();
        exception.Message.ShouldNotContain("top-secret-token");
    }

    [Fact]
    public async Task SendRawRequestAsync_ErrorPage_LogsStatusAndLengthWithoutBody()
    {
        ILogger<UTorrentHttpService> logger = Substitute.For<ILogger<UTorrentHttpService>>();
        (UTorrentHttpService service, FakeHttpMessageHandler handler) = CreateService(HttpAuthType.Basic, logger);
        const string body = "proxy error page token=top-secret-token";
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)
        {
            Content = new StringContent(body),
        }));

        UTorrentException exception = await Should.ThrowAsync<UTorrentException>(
            () => service.SendRawRequestAsync(new UTorrentRequest { Action = "list" }, "GUID=abc"));

        logger.HasLogContaining(LogLevel.Error, $"response body length {body.Length}").ShouldBeTrue();
        logger.HasLogContaining(LogLevel.Error, "BadGateway").ShouldBeTrue();
        logger.HasNoLogContaining(LogLevel.Error, "top-secret-token").ShouldBeTrue();
        exception.Message.ShouldNotContain("top-secret-token");
    }
}
