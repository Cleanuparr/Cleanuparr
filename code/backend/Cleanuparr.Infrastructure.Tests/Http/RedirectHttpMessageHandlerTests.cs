using System.Net;
using System.Net.Http.Headers;
using Cleanuparr.Infrastructure.Http.DynamicHttpClientSystem;
using Microsoft.Extensions.Http;
using Polly;
using Polly.Extensions.Http;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Http;

public sealed class RedirectHttpMessageHandlerTests
{
    private sealed record CapturedRequest(
        Uri RequestUri,
        string Method,
        Dictionary<string, string[]> Headers,
        string? Body,
        Version Version,
        HttpVersionPolicy VersionPolicy,
        Dictionary<string, object?> Options);

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        public List<CapturedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string? body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Dictionary<string, string[]> headers = new(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, IEnumerable<string>> header in request.Headers)
            {
                headers[header.Key] = header.Value.ToArray();
            }

            Dictionary<string, object?> options = [];
            foreach (KeyValuePair<string, object?> option in request.Options)
            {
                options[option.Key] = option.Value;
            }

            Requests.Add(new CapturedRequest(
                request.RequestUri!,
                request.Method.Method,
                headers,
                body,
                request.Version,
                request.VersionPolicy,
                options));

            HttpResponseMessage response = _responder(request);
            response.RequestMessage ??= request;
            return response;
        }
    }

    private sealed class TrackingContent : HttpContent
    {
        public bool Disposed { get; private set; }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            Task.CompletedTask;

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private static HttpResponseMessage Redirect(HttpStatusCode statusCode, string location) =>
        new(statusCode)
        {
            Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) },
        };

    private static (HttpClient client, StubHandler handler) CreateClient(Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        StubHandler stub = new(responder);
        RedirectHttpMessageHandler redirect = new() { InnerHandler = stub };
        return (new HttpClient(redirect), stub);
    }

    private static (HttpClient client, StubHandler handler) CreateRedirectOnceClient(HttpStatusCode statusCode, string location)
    {
        int calls = 0;
        return CreateClient(_ =>
        {
            calls++;
            return calls == 1 ? Redirect(statusCode, location) : new HttpResponseMessage(HttpStatusCode.OK);
        });
    }

    private static HttpRequestMessage CreateSignedRequest(Uri uri)
    {
        HttpRequestMessage request = new(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("X-Api-Key", "secret");
        request.Headers.TryAddWithoutValidation("Cookie", "session=abc");
        request.Headers.TryAddWithoutValidation("X-Custom", "value");
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        request.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip");
        request.Headers.TryAddWithoutValidation("Accept-Language", "en-US");
        request.Headers.TryAddWithoutValidation("User-Agent", "CleanuparrTest/1.0");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token");
        return request;
    }

    [Fact]
    public async Task SendAsync_SameHostRedirect_KeepsCustomHeadersAndDropsAuthorization()
    {
        (HttpClient client, StubHandler handler) = CreateRedirectOnceClient(HttpStatusCode.Found, "/next");
        using HttpRequestMessage request = CreateSignedRequest(new Uri("http://localhost:8080/start"));

        using HttpResponseMessage response = await client.SendAsync(request);

        handler.Requests.Count.ShouldBe(2);
        CapturedRequest redirected = handler.Requests[1];
        redirected.RequestUri.ShouldBe(new Uri("http://localhost:8080/next"));
        redirected.Headers.ShouldContainKey("X-Api-Key");
        redirected.Headers["X-Api-Key"].ShouldBe(["secret"]);
        redirected.Headers.ShouldContainKey("Cookie");
        redirected.Headers.ShouldContainKey("X-Custom");
        redirected.Headers.ShouldNotContainKey("Authorization");
    }

    [Fact]
    public async Task SendAsync_NoRedirect_PassesAllHeadersThrough()
    {
        (HttpClient client, StubHandler handler) = CreateClient(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using HttpRequestMessage request = CreateSignedRequest(new Uri("http://localhost/start"));

        using HttpResponseMessage response = await client.SendAsync(request);

        handler.Requests.Single().Headers.ShouldContainKey("X-Api-Key");
        handler.Requests.Single().Headers.ShouldContainKey("Authorization");
    }

    [Theory]
    [InlineData("http://other.local/next")]
    [InlineData("http://localhost:9090/next")]
    public async Task SendAsync_ChangedHostOrPort_DropsCustomHeadersAndKeepsStandardHeaders(string location)
    {
        (HttpClient client, StubHandler handler) = CreateRedirectOnceClient(HttpStatusCode.Found, location);
        using HttpRequestMessage request = CreateSignedRequest(new Uri("http://localhost:8080/start"));

        using HttpResponseMessage response = await client.SendAsync(request);

        handler.Requests.Count.ShouldBe(2);
        CapturedRequest redirected = handler.Requests[1];
        redirected.Headers.ShouldNotContainKey("X-Api-Key");
        redirected.Headers.ShouldNotContainKey("Cookie");
        redirected.Headers.ShouldNotContainKey("X-Custom");
        redirected.Headers.ShouldNotContainKey("Authorization");
        redirected.Headers["Accept"].ShouldBe(["application/json"]);
        redirected.Headers["Accept-Encoding"].ShouldBe(["gzip"]);
        redirected.Headers["Accept-Language"].ShouldBe(["en-US"]);
        redirected.Headers["User-Agent"].ShouldBe(["CleanuparrTest/1.0"]);
    }

    [Theory]
    [InlineData("https://localhost:9443/next")]
    [InlineData("https://localhost:8443/next")]
    public async Task SendAsync_HttpToHttpsSameHost_KeepsCustomHeaders(string location)
    {
        (HttpClient client, StubHandler handler) = CreateRedirectOnceClient(HttpStatusCode.Found, location);
        using HttpRequestMessage request = CreateSignedRequest(new Uri("http://localhost:8080/start"));

        using HttpResponseMessage response = await client.SendAsync(request);

        handler.Requests.Count.ShouldBe(2);
        CapturedRequest redirected = handler.Requests[1];
        redirected.Headers["X-Api-Key"].ShouldBe(["secret"]);
        redirected.Headers["Cookie"].ShouldBe(["session=abc"]);
        redirected.Headers["X-Custom"].ShouldBe(["value"]);
        redirected.Headers.ShouldNotContainKey("Authorization");
    }

    [Fact]
    public async Task SendAsync_HttpsToHttp_ReturnsRedirectUnfollowed()
    {
        (HttpClient client, StubHandler handler) = CreateClient(_ => Redirect(HttpStatusCode.Found, "http://localhost/next"));
        using HttpRequestMessage request = CreateSignedRequest(new Uri("https://localhost/start"));

        using HttpResponseMessage response = await client.SendAsync(request);

        handler.Requests.Count.ShouldBe(1);
        response.StatusCode.ShouldBe(HttpStatusCode.Found);
        response.Headers.Location.ShouldBe(new Uri("http://localhost/next"));
        response.RequestMessage!.RequestUri.ShouldBe(new Uri("https://localhost/start"));
    }

    [Theory]
    [InlineData("ftp://localhost/next")]
    [InlineData("mailto:admin@localhost")]
    public async Task SendAsync_NonHttpTarget_ReturnsRedirectUnfollowed(string location)
    {
        (HttpClient client, StubHandler handler) = CreateClient(_ => Redirect(HttpStatusCode.Found, location));
        using HttpRequestMessage request = CreateSignedRequest(new Uri("http://localhost/start"));

        using HttpResponseMessage response = await client.SendAsync(request);

        handler.Requests.Count.ShouldBe(1);
        response.StatusCode.ShouldBe(HttpStatusCode.Found);
    }

    [Fact]
    public async Task SendAsync_RawRelativeLocationHeader_IsFollowedOnSameHost()
    {
        (HttpClient client, StubHandler handler) = CreateClient(sent =>
        {
            if (sent.RequestUri!.AbsolutePath == "/next")
            {
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            HttpResponseMessage redirect = new(HttpStatusCode.Found);
            redirect.Headers.TryAddWithoutValidation("Location", "/next");
            return redirect;
        });

        using HttpResponseMessage response = await client.GetAsync("http://localhost/start");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        handler.Requests.Count.ShouldBe(2);
    }

    [Theory]
    [InlineData(HttpStatusCode.MultipleChoices)]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.Found)]
    public async Task SendAsync_PostRedirect_BecomesGetWithoutContent(HttpStatusCode statusCode)
    {
        (HttpClient client, StubHandler handler) = CreateRedirectOnceClient(statusCode, "/next");
        using HttpRequestMessage request = new(HttpMethod.Post, "http://localhost/start")
        {
            Content = new StringContent("payload"),
        };

        using HttpResponseMessage response = await client.SendAsync(request);

        handler.Requests.Count.ShouldBe(2);
        handler.Requests[1].Method.ShouldBe("GET");
        handler.Requests[1].Body.ShouldBeNull();
    }

    [Theory]
    [InlineData("PUT", "GET", true)]
    [InlineData("GET", "GET", false)]
    [InlineData("HEAD", "HEAD", false)]
    public async Task SendAsync_SeeOther_UsesGetExceptForGetAndHead(string method, string expectedMethod, bool expectBodyDropped)
    {
        (HttpClient client, StubHandler handler) = CreateRedirectOnceClient(HttpStatusCode.SeeOther, "/next");
        using HttpRequestMessage request = new(new HttpMethod(method), "http://localhost/start")
        {
            Content = new StringContent("payload"),
        };

        using HttpResponseMessage response = await client.SendAsync(request);

        handler.Requests[1].Method.ShouldBe(expectedMethod);
        (handler.Requests[1].Body is null).ShouldBe(expectBodyDropped);
    }

    [Theory]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    public async Task SendAsync_307And308_KeepMethodAndContent(HttpStatusCode statusCode)
    {
        (HttpClient client, StubHandler handler) = CreateRedirectOnceClient(statusCode, "/next");
        using HttpRequestMessage request = new(HttpMethod.Post, "http://localhost/start")
        {
            Content = new StringContent("payload"),
        };

        using HttpResponseMessage response = await client.SendAsync(request);

        handler.Requests[1].Method.ShouldBe("POST");
        handler.Requests[1].Body.ShouldBe("payload");
    }

    [Fact]
    public async Task SendAsync_FiftyRedirects_AreFollowed()
    {
        int calls = 0;
        (HttpClient client, StubHandler handler) = CreateClient(_ =>
        {
            calls++;
            return calls <= 50
                ? Redirect(HttpStatusCode.Found, $"/hop{calls}")
                : new HttpResponseMessage(HttpStatusCode.OK);
        });

        using HttpResponseMessage response = await client.GetAsync("http://localhost/start");

        calls.ShouldBe(51);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task SendAsync_MoreThanFiftyRedirects_ReturnsLastRedirect()
    {
        int calls = 0;
        (HttpClient client, StubHandler handler) = CreateClient(_ =>
        {
            calls++;
            return Redirect(HttpStatusCode.Found, $"/hop{calls}");
        });

        using HttpResponseMessage response = await client.GetAsync("http://localhost/start");

        calls.ShouldBe(51);
        response.StatusCode.ShouldBe(HttpStatusCode.Found);
        response.Headers.Location.ShouldBe(new Uri("/hop51", UriKind.Relative));
    }

    [Theory]
    [InlineData("/next/path?q=1", "#old", "http://localhost/next/path?q=1#old")]
    [InlineData("/next#new", "#old", "http://localhost/next#new")]
    public async Task SendAsync_RelativeLocation_ResolvesAndKeepsAddressFragment(string location, string oldFragment, string expected)
    {
        int calls = 0;
        (HttpClient client, StubHandler handler) = CreateClient(_ =>
        {
            calls++;
            return calls == 1 ? Redirect(HttpStatusCode.Found, location) : new HttpResponseMessage(HttpStatusCode.OK);
        });

        using HttpResponseMessage response = await client.GetAsync($"http://localhost/start{oldFragment}");

        handler.Requests.Count.ShouldBe(2);
        handler.Requests[1].RequestUri.ShouldBe(new Uri(expected));
        response.RequestMessage!.RequestUri.ShouldBe(new Uri(expected));
    }

    [Fact]
    public async Task SendAsync_FinalResponse_HoldsFinalAddress()
    {
        (HttpClient client, StubHandler handler) = CreateRedirectOnceClient(HttpStatusCode.Found, "http://other.local/end");
        using HttpRequestMessage request = CreateSignedRequest(new Uri("http://localhost/start"));

        using HttpResponseMessage response = await client.SendAsync(request);

        response.RequestMessage!.RequestUri.ShouldBe(new Uri("http://other.local/end"));
        request.RequestUri.ShouldBe(new Uri("http://localhost/start"));
    }

    [Fact]
    public async Task SendAsync_DisposesIntermediateResponse()
    {
        TrackingContent content = new();
        int calls = 0;
        (HttpClient client, StubHandler handler) = CreateClient(_ =>
        {
            calls++;
            return calls == 1
                ? new HttpResponseMessage(HttpStatusCode.Found)
                {
                    Headers = { Location = new Uri("/next", UriKind.Relative) },
                    Content = content,
                }
                : new HttpResponseMessage(HttpStatusCode.OK);
        });

        using HttpResponseMessage response = await client.GetAsync("http://localhost/start");

        content.Disposed.ShouldBeTrue();
    }

    [Fact]
    public async Task SendAsync_PreservesVersionAndRequestOptions()
    {
        (HttpClient client, StubHandler handler) = CreateRedirectOnceClient(HttpStatusCode.Found, "/next");
        using HttpRequestMessage request = new(HttpMethod.Get, "http://localhost/start")
        {
            Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };
        HttpRequestOptionsKey<string> optionKey = new("custom-option");
        request.Options.Set(optionKey, "value");

        using HttpResponseMessage response = await client.SendAsync(request);

        CapturedRequest redirected = handler.Requests[1];
        redirected.Version.ShouldBe(HttpVersion.Version20);
        redirected.VersionPolicy.ShouldBe(HttpVersionPolicy.RequestVersionExact);
        redirected.Options["custom-option"].ShouldBe("value");
    }

    [Fact]
    public async Task SendAsync_CancelledBetweenHops_Throws()
    {
        using CancellationTokenSource cts = new();
        StubHandler stub = new(_ =>
        {
            cts.Cancel();
            return Redirect(HttpStatusCode.Found, "/next");
        });
        RedirectHttpMessageHandler redirect = new() { InnerHandler = stub };
        using HttpClient client = new(redirect);

        await Should.ThrowAsync<OperationCanceledException>(
            () => client.GetAsync("http://localhost/start", cts.Token));
    }

    [Fact]
    public async Task SendAsync_Retry_BeginsAtOriginalAddressWithAllHeaders()
    {
        StubHandler stub = new(request =>
            request.RequestUri!.Host == "localhost"
                ? Redirect(HttpStatusCode.Found, "http://other.local/end")
                : new HttpResponseMessage(HttpStatusCode.InternalServerError));
        RedirectHttpMessageHandler redirect = new() { InnerHandler = stub };
        PolicyHttpMessageHandler retry = new(HttpPolicyExtensions.HandleTransientHttpError().RetryAsync(1))
        {
            InnerHandler = redirect,
        };
        using HttpClient client = new(retry);
        using HttpRequestMessage request = CreateSignedRequest(new Uri("http://localhost/start"));

        using HttpResponseMessage response = await client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        stub.Requests.Count.ShouldBe(4);
        stub.Requests[0].RequestUri.ShouldBe(new Uri("http://localhost/start"));
        stub.Requests[2].RequestUri.ShouldBe(new Uri("http://localhost/start"));
        stub.Requests[2].Headers["X-Api-Key"].ShouldBe(["secret"]);
        stub.Requests[2].Headers["Cookie"].ShouldBe(["session=abc"]);
        stub.Requests[2].Headers["X-Custom"].ShouldBe(["value"]);
        stub.Requests[2].Headers["Authorization"].ShouldBe(["Bearer token"]);
        stub.Requests[1].Headers.ShouldNotContainKey("X-Api-Key");
        stub.Requests[3].Headers.ShouldNotContainKey("X-Api-Key");
        request.RequestUri.ShouldBe(new Uri("http://localhost/start"));
        request.Headers.Contains("X-Api-Key").ShouldBeTrue();
    }
}
