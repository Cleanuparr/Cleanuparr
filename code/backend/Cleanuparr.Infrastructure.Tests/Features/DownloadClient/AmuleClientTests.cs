using System.Net;
using Cleanuparr.Domain.Entities.Amule.Request;
using Cleanuparr.Domain.Entities.Amule.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.DownloadClient.Amule;
using Cleanuparr.Infrastructure.Http.DynamicHttpClientSystem;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient;

public class AmuleClientTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 29, 12, 0, 0, TimeSpan.Zero);

    private static (AmuleClient client, FakeHttpMessageHandler handler, FakeTimeProvider time) CreateClient(string urlBase = "")
    {
        FakeHttpMessageHandler handler = new();
        FakeTimeProvider time = new(Now);
        DownloadClientConfig config = new()
        {
            Name = "amule",
            TypeName = DownloadClientTypeName.Amule,
            Type = DownloadClientType.Torrent,
            Host = new Uri("http://localhost:4711"),
            UrlBase = urlBase,
            Password = "secret",
        };

        return (new AmuleClient(config, new HttpClient(handler), time), handler, time);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body) };

    private static HttpResponseMessage Login(string token = "jwt-1", string role = "admin", long? expiresAt = null) =>
        Json(HttpStatusCode.OK, $$"""{"token":"{{token}}","role":"{{role}}","expires_at":{{expiresAt ?? Now.AddHours(24).ToUnixTimeSeconds()}},"session_id":"s"}""");

    private static bool IsLogin(HttpRequestMessage request) => request.RequestUri!.AbsolutePath.EndsWith("/auth/login");

    private static void Route(FakeHttpMessageHandler handler, Func<HttpRequestMessage, HttpResponseMessage> other) =>
        handler.SetupResponse((request, _) => Task.FromResult(IsLogin(request) ? Login() : other(request)));

    [Fact]
    public async Task Login_SendsPasswordBodyAndIncludeTokenQuery()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        handler.SetupResponse((_, _) => Task.FromResult(Login()));

        await client.LoginAsync();

        handler.CapturedRequests[0].Method.ShouldBe(HttpMethod.Post);
        handler.CapturedRequests[0].RequestUri!.AbsolutePath.ShouldBe("/api/v1/auth/login");
        handler.CapturedRequests[0].RequestUri!.Query.ShouldBe("?include_token=true");
        handler.CapturedRequestBodies[0].ShouldBe("""{"password":"secret"}""");
    }

    [Fact]
    public async Task Request_LogsInFirstAndSendsBearerToken()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        Route(handler, _ => Json(HttpStatusCode.OK, """{"categories":[]}"""));

        await client.GetCategoriesAsync();

        handler.CapturedRequests.Count.ShouldBe(2);
        handler.CapturedRequests[1].Headers.Authorization!.Scheme.ShouldBe("Bearer");
        handler.CapturedRequests[1].Headers.Authorization!.Parameter.ShouldBe("jwt-1");
    }

    [Fact]
    public async Task Request_RespectsUrlBase()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient("/amule/");
        Route(handler, _ => Json(HttpStatusCode.OK, """{"categories":[]}"""));

        await client.GetCategoriesAsync();

        handler.CapturedRequests[0].RequestUri!.AbsolutePath.ShouldBe("/amule/api/v1/auth/login");
        handler.CapturedRequests[1].RequestUri!.AbsolutePath.ShouldBe("/amule/api/v1/categories");
    }

    [Fact]
    public async Task ListCalls_AskForTheWholeCollection()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        Route(handler, _ => Json(HttpStatusCode.OK, "{}"));

        await client.GetDownloadsAsync();
        await client.GetSharedAsync();
        await client.GetCategoriesAsync();

        handler.CapturedRequests[1].RequestUri!.PathAndQuery.ShouldBe("/api/v1/downloads?status=all&limit=1000000000");
        handler.CapturedRequests[2].RequestUri!.PathAndQuery.ShouldBe("/api/v1/shared?limit=1000000000");
        handler.CapturedRequests[3].RequestUri!.PathAndQuery.ShouldBe("/api/v1/categories?limit=1000000000");
    }

    [Fact]
    public async Task GetPreferencesAsync_ReadsTheDirectories()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        Route(handler, _ => Json(HttpStatusCode.OK, """{"general":{},"directories":{"incoming_path":"/downloads/incoming","temp_path":"/downloads/temp"}}"""));

        AmulePreferencesResponse? preferences = await client.GetPreferencesAsync();

        preferences!.Directories!.IncomingPath.ShouldBe("/downloads/incoming");
        preferences.Directories.TempPath.ShouldBe("/downloads/temp");
        handler.CapturedRequests[1].RequestUri!.PathAndQuery.ShouldBe("/api/v1/preferences");
    }

    [Fact]
    public async Task GetDownloadsAsync_MissingDownloadsField_ReturnsNull()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        Route(handler, _ => Json(HttpStatusCode.OK, "{}"));

        (await client.GetDownloadsAsync()).ShouldBeNull();
    }

    [Fact]
    public async Task GetDownloadsAsync_ParsesRows()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        Route(handler, _ => Json(HttpStatusCode.OK, """
            {"downloads":[{"hash":"abc","name":"n","status":"downloading","size_bytes":10,"sources":{"total":2,"unavailable":1},"progress":{"percent":12.5}}],"total":1}
            """));

        List<AmuleDownload>? downloads = await client.GetDownloadsAsync();

        downloads.ShouldNotBeNull().ShouldHaveSingleItem().Sources!.Total.ShouldBe(2);
    }

    [Fact]
    public async Task Health_NeedsNoLogin()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        handler.SetupResponse((_, _) => Task.FromResult(Json(HttpStatusCode.OK, """{"status":"ok","ec_connected":true,"snapshot_ready":false}""")));

        AmuleHealthResponse? health = await client.GetHealthAsync();

        health!.EcConnected.ShouldBeTrue();
        health.SnapshotReady.ShouldBeFalse();
        handler.CapturedRequests.ShouldHaveSingleItem().Headers.Authorization.ShouldBeNull();
    }

    [Fact]
    public async Task GetVersionAsync_SendsNoAuthorization()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        handler.SetupResponse((_, _) => Task.FromResult(Json(HttpStatusCode.OK, """{"amuleapi_version":"3.2.0"}""")));

        AmuleVersionResponse? version = await client.GetVersionAsync();

        version!.AmuleapiVersion.ShouldBe("3.2.0");
        handler.CapturedRequests.ShouldHaveSingleItem().Headers.Authorization.ShouldBeNull();
    }

    [Fact]
    public async Task Token_IsReusedUntilThirtySecondsBeforeExpiry()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, FakeTimeProvider time) = CreateClient();
        handler.SetupResponse((request, _) => Task.FromResult(IsLogin(request)
            ? Login(expiresAt: Now.AddMinutes(10).ToUnixTimeSeconds())
            : Json(HttpStatusCode.OK, "{}")));

        await client.GetCategoriesAsync();
        time.Advance(TimeSpan.FromMinutes(9));
        await client.GetCategoriesAsync();
        handler.CapturedRequests.Count(IsLogin).ShouldBe(1);

        time.Advance(TimeSpan.FromSeconds(31));
        await client.GetCategoriesAsync();
        handler.CapturedRequests.Count(IsLogin).ShouldBe(2);
    }

    [Fact]
    public async Task Login_ExpiryIsNotADateInSeconds_LogsInAgainOnTheNextRequest()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        handler.SetupResponse((request, _) => Task.FromResult(IsLogin(request)
            ? Login(expiresAt: 1_700_000_000_000L)
            : Json(HttpStatusCode.OK, "{}")));

        await client.GetCategoriesAsync();
        await client.GetCategoriesAsync();

        handler.CapturedRequests.Count(IsLogin).ShouldBe(2);
    }

    [Fact]
    public async Task Unauthorized_LogsInAgainAndRetriesOnce()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        int logins = 0;
        handler.SetupResponse((request, _) =>
        {
            if (IsLogin(request))
            {
                logins++;
                return Task.FromResult(Login(token: $"jwt-{logins}"));
            }

            bool stale = request.Headers.Authorization!.Parameter == "jwt-1";
            return Task.FromResult(stale
                ? Json(HttpStatusCode.Unauthorized, """{"error":{"code":"unauthorized","message":"expired"}}""")
                : Json(HttpStatusCode.OK, """{"categories":[{"index":0,"name":"Default"}]}"""));
        });

        List<AmuleCategory>? categories = await client.GetCategoriesAsync();

        categories.ShouldNotBeNull().ShouldHaveSingleItem();
        logins.ShouldBe(2);
        handler.CapturedRequests.Count.ShouldBe(4);
    }

    [Fact]
    public async Task Unauthorized_TwiceInARow_Throws()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        Route(handler, _ => Json(HttpStatusCode.Unauthorized, """{"error":{"code":"unauthorized","message":"missing bearer token"}}"""));

        AmuleClientException exception = await Should.ThrowAsync<AmuleClientException>(() => client.GetCategoriesAsync());

        exception.Message.ShouldContain("unauthorized");
        handler.CapturedRequests.Count(IsLogin).ShouldBe(2);
        handler.CapturedRequests.Count(x => !IsLogin(x)).ShouldBe(2);
    }

    [Fact]
    public async Task Login_GuestRole_Throws()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        handler.SetupResponse((_, _) => Task.FromResult(Login(role: "guest")));

        AmuleClientException exception = await Should.ThrowAsync<AmuleClientException>(() => client.LoginAsync());

        exception.Message.ShouldContain("guest");
    }

    [Fact]
    public async Task Login_NotFound_PointsToAmuleApiVersion()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));

        AmuleClientException exception = await Should.ThrowAsync<AmuleClientException>(() => client.LoginAsync());

        exception.Message.ShouldContain("aMule 3.2.0+");
        exception.Message.ShouldContain("amuleapi");
    }

    [Fact]
    public async Task Login_WrongPassword_ThrowsWithErrorCode()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        handler.SetupResponse((_, _) => Task.FromResult(Json(HttpStatusCode.Unauthorized, """{"error":{"code":"invalid_credentials","message":"bad password"}}""")));

        AmuleClientException exception = await Should.ThrowAsync<AmuleClientException>(() => client.LoginAsync());

        exception.Message.ShouldContain("invalid_credentials");
        exception.Message.ShouldContain("bad password");
    }

    [Fact]
    public async Task Login_ResponseWithoutToken_Throws()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        handler.SetupResponse((_, _) => Task.FromResult(Json(HttpStatusCode.OK, """{"role":"admin"}""")));

        await Should.ThrowAsync<AmuleClientException>(() => client.LoginAsync());
    }

    [Fact]
    public async Task DeleteSharedFileAsync_SendsConfirmedTargetBody()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        Route(handler, _ => new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.DeleteSharedFileAsync(AmuleTestData.Hash, new AmuleSharedConfirmedTarget
        {
            Ecid = 69,
            Name = "Shared.Movie.2020.mkv",
            Directory = "/downloads/incoming",
            Incomplete = false,
        });

        handler.CapturedRequests[1].Method.ShouldBe(HttpMethod.Delete);
        handler.CapturedRequests[1].RequestUri!.AbsolutePath.ShouldBe($"/api/v1/shared/{AmuleTestData.Hash}");
        handler.CapturedRequestBodies[1].ShouldBe("""{"confirmed_target":{"ecid":69,"name":"Shared.Movie.2020.mkv","directory":"/downloads/incoming","incomplete":false}}""");
    }

    [Fact]
    public async Task DeleteDownloadAsync_SendsNoBody()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        Route(handler, _ => new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.DeleteDownloadAsync(AmuleTestData.Hash);

        handler.CapturedRequests[1].Method.ShouldBe(HttpMethod.Delete);
        handler.CapturedRequests[1].RequestUri!.AbsolutePath.ShouldBe($"/api/v1/downloads/{AmuleTestData.Hash}");
        handler.CapturedRequestBodies[1].ShouldBeNull();
    }

    [Fact]
    public async Task DeleteSharedFileAsync_Conflict_ThrowsWithErrorCode()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        Route(handler, _ => Json(HttpStatusCode.Conflict, """{"error":{"code":"selection_changed","message":"the file changed"}}"""));

        AmuleClientException exception = await Should.ThrowAsync<AmuleClientException>(() =>
            client.DeleteSharedFileAsync(AmuleTestData.Hash, new AmuleSharedConfirmedTarget()));

        exception.Message.ShouldContain("409");
        exception.Message.ShouldContain("selection_changed");
    }

    [Fact]
    public async Task SetActionAsync_SendsOnlyTheAction()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        Route(handler, _ => Json(HttpStatusCode.OK, "{}"));

        await client.SetActionAsync(AmuleTestData.Hash, "resume");

        handler.CapturedRequests[1].Method.ShouldBe(HttpMethod.Patch);
        handler.CapturedRequestBodies[1].ShouldBe("""{"action":"resume"}""");
    }

    [Fact]
    public async Task GetSharedFileAsync_NotFound_ReturnsNull()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        Route(handler, _ => Json(HttpStatusCode.NotFound, """{"error":{"code":"not_found","message":"no such file"}}"""));

        (await client.GetSharedFileAsync(AmuleTestData.Hash)).ShouldBeNull();
    }

    [Fact]
    public async Task GetSharedFileAsync_ParsesDetail()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        Route(handler, _ => Json(HttpStatusCode.OK, """{"hash":"abc","ecid":69,"directory":"/downloads/incoming","incomplete":false,"last_upload_at":null}"""));

        AmuleSharedFileDetail? detail = await client.GetSharedFileAsync("abc");

        detail!.Ecid.ShouldBe(69);
        detail.Directory.ShouldBe("/downloads/incoming");
        detail.LastUploadAt.ShouldBeNull();
    }

    [Fact]
    public async Task Request_BodyThatIsNotJson_ThrowsWithBody()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        Route(handler, _ => Json(HttpStatusCode.OK, "<html>login</html>"));

        AmuleClientException exception = await Should.ThrowAsync<AmuleClientException>(() => client.GetDownloadsAsync());

        exception.Message.ShouldContain("<html>login</html>");
    }

    [Fact]
    public async Task Request_TimesOut_ThrowsWithRequestContext()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        handler.SetupThrow(new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout"));

        AmuleClientException exception = await Should.ThrowAsync<AmuleClientException>(() => client.GetHealthAsync());

        exception.Message.ShouldContain("aMule request failed for GET health");
    }

    [Fact]
    public async Task Request_ConnectionFails_ThrowsWithRequestContext()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        handler.SetupThrow(new HttpRequestException("connection refused"));

        AmuleClientException exception = await Should.ThrowAsync<AmuleClientException>(() => client.GetHealthAsync());

        exception.Message.ShouldContain("connection refused");
    }

    [Fact]
    public async Task ConcurrentRequests_LogInOnce()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        TaskCompletionSource releaseLogin = new(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.SetupResponse(async (request, _) =>
        {
            if (!IsLogin(request))
            {
                return Json(HttpStatusCode.OK, "{}");
            }

            await releaseLogin.Task;
            return Login();
        });

        List<Task> calls = Enumerable.Range(0, 8).Select(_ => client.GetCategoriesAsync()).ToList<Task>();
        releaseLogin.SetResult();
        await Task.WhenAll(calls);

        handler.CapturedRequests.Count(IsLogin).ShouldBe(1);
    }

    [Fact]
    public async Task Request_WhenBodyStalls_ThrowsWithRequestContext()
    {
        (AmuleClient client, FakeHttpMessageHandler handler, _) = CreateClient();
        StalledResponse stalled = new(TimeSpan.FromSeconds(5));
        handler.SetupResponse((_, _) => Task.FromResult(stalled.CreateResponse()));

        Task<AmuleHealthResponse?> request = client.GetHealthAsync();
        await stalled.TimeoutAsync();

        AmuleClientException exception = await Should.ThrowAsync<AmuleClientException>(
            () => request.WaitAsync(TimeSpan.FromSeconds(30)));
        exception.Message.ShouldContain("aMule request failed for GET health");
        exception.InnerException.ShouldBeOfType<ResponseBodyTimeoutException>();
    }
}
