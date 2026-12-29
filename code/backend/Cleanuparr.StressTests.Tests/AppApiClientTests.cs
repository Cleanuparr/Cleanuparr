using System.Net;
using System.Text;
using Cleanuparr.StressTests.Driver;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class AppApiClientTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Request_after_45_minutes_logs_in_again_with_stored_credentials()
    {
        ManualTimeProvider time = new(Start);
        StubHandler handler = new();
        using HttpClient http = new(handler) { BaseAddress = new Uri("http://localhost") };
        AppApiClient client = new(http, time);

        await client.LoginAsync("admin", "secret");
        time.Advance(TimeSpan.FromMinutes(44));
        (await client.GetStatusCodeAsync("/api/jobs")).ShouldBe(200);
        handler.LoginCount.ShouldBe(1);

        time.Advance(TimeSpan.FromMinutes(1));
        (await client.GetStatusCodeAsync("/api/jobs")).ShouldBe(200);

        handler.LoginCount.ShouldBe(2);
        handler.LastLoginBody.ShouldNotBeNull().ShouldContain("\"password\":\"secret\"");
        handler.AuthorizationHeaders[^1].ShouldBe("Bearer token-2");
    }

    [Fact]
    public async Task Concurrent_requests_after_expiry_log_in_once()
    {
        ManualTimeProvider time = new(Start);
        StubHandler handler = new() { LoginDelay = TimeSpan.FromMilliseconds(50) };
        using HttpClient http = new(handler) { BaseAddress = new Uri("http://localhost") };
        AppApiClient client = new(http, time);
        await client.LoginAsync("admin", "secret");

        time.Advance(TimeSpan.FromMinutes(46));
        int[] statuses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => client.GetStatusCodeAsync("/api/jobs")));

        statuses.ShouldAllBe(status => status == 200);
        handler.LoginCount.ShouldBe(2);
    }

    [Fact]
    public async Task Token_travels_on_each_request_and_not_on_the_shared_client_headers()
    {
        StubHandler handler = new();
        using HttpClient http = new(handler) { BaseAddress = new Uri("http://localhost") };
        AppApiClient client = new(http, new ManualTimeProvider(Start));

        await client.LoginAsync("admin", "secret");
        (await client.GetStatusCodeAsync("/api/jobs")).ShouldBe(200);

        handler.AuthorizationHeaders.ShouldBe(["Bearer token-1"]);
        http.DefaultRequestHeaders.Authorization.ShouldBeNull();
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private int _loginCount;

        public int LoginCount => Volatile.Read(ref _loginCount);

        public TimeSpan LoginDelay { get; set; }

        public string? LastLoginBody { get; private set; }

        public List<string?> AuthorizationHeaders { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (path == "/api/auth/login")
            {
                if (LoginDelay > TimeSpan.Zero)
                {
                    await Task.Delay(LoginDelay, cancellationToken);
                }

                int number = Interlocked.Increment(ref _loginCount);
                LastLoginBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
                string body = "{\"tokens\":{\"accessToken\":\"token-" + number.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"}}";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                };
            }

            string? authorization = request.Headers.Authorization?.ToString();
            lock (AuthorizationHeaders)
            {
                AuthorizationHeaders.Add(authorization);
            }

            if (authorization != $"Bearer token-{LoginCount}")
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            };
        }
    }
}
