using System.Net;
using System.Text;
using System.Text.Json;
using Cleanuparr.Domain.Entities.Amule.Request;
using Cleanuparr.Domain.Entities.Amule.Response;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Domain.Helpers;
using Cleanuparr.Infrastructure.Json;
using Cleanuparr.Persistence.Models.Configuration;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.Amule;

/// <summary>
/// Raw HTTP client for the amuleapi REST daemon (<c>{host}/api/v1/...</c>).
/// Logs in on demand and reuses the JWT until shortly before it expires.
/// </summary>
public sealed class AmuleClient
{
    private const string WholeCollection = "limit=1000000000";
    private static readonly TimeSpan TokenExpiryMargin = TimeSpan.FromSeconds(30);

    private readonly DownloadClientConfig _config;
    private readonly HttpClient _httpClient;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _loginLock = new(1, 1);
    private volatile AmuleSession? _session;

    public AmuleClient(DownloadClientConfig config, HttpClient httpClient, TimeProvider? timeProvider = null)
    {
        _config = config;
        _httpClient = httpClient;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Reads the daemon state. This call needs no login.
    /// </summary>
    public async Task<AmuleHealthResponse?> GetHealthAsync() =>
        await SendAsync<AmuleHealthResponse>(HttpMethod.Get, "health", null, null, authenticated: false);

    /// <summary>
    /// Reads the amuleapi version. This call needs no login.
    /// </summary>
    public async Task<AmuleVersionResponse?> GetVersionAsync() =>
        await SendAsync<AmuleVersionResponse>(HttpMethod.Get, "version", null, null, authenticated: false);

    /// <summary>
    /// Logs in with the configured password and caches the token.
    /// </summary>
    public async Task LoginAsync()
    {
        await _loginLock.WaitAsync();

        try
        {
            await LoginCoreAsync();
        }
        finally
        {
            _loginLock.Release();
        }
    }

    public async Task<List<AmuleDownload>?> GetDownloadsAsync() =>
        (await SendAsync<AmuleDownloadsResponse>(HttpMethod.Get, "downloads", $"status=all&{WholeCollection}", null))?.Downloads;

    public async Task<List<AmuleSharedFile>?> GetSharedAsync() =>
        (await SendAsync<AmuleSharedResponse>(HttpMethod.Get, "shared", WholeCollection, null))?.Shared;

    /// <summary>
    /// Fetches one shared file. Gives null when aMule no longer shares it.
    /// </summary>
    public async Task<AmuleSharedFileDetail?> GetSharedFileAsync(string hash)
    {
        (HttpStatusCode status, string body) = await SendAsync(HttpMethod.Get, $"shared/{Uri.EscapeDataString(hash)}", null, null);

        if (status is HttpStatusCode.NotFound)
        {
            return null;
        }

        return Deserialize<AmuleSharedFileDetail>(HttpMethod.Get, $"shared/{hash}", status, body);
    }

    public async Task<AmulePreferencesResponse?> GetPreferencesAsync() =>
        await SendAsync<AmulePreferencesResponse>(HttpMethod.Get, "preferences", null, null);

    public async Task<List<AmuleCategory>?> GetCategoriesAsync() =>
        (await SendAsync<AmuleCategoriesResponse>(HttpMethod.Get, "categories", WholeCollection, null))?.Categories;

    /// <param name="action">One of <c>pause</c>, <c>stop</c> or <c>resume</c>.</param>
    public async Task SetActionAsync(string hash, string action) =>
        await SendAsync<object>(HttpMethod.Patch, $"downloads/{Uri.EscapeDataString(hash)}", null, new AmuleDownloadActionRequest { Action = action });

    /// <summary>
    /// Cancels an active download and removes its partial files.
    /// </summary>
    public async Task DeleteDownloadAsync(string hash) =>
        await SendAsync<object>(HttpMethod.Delete, $"downloads/{Uri.EscapeDataString(hash)}", null, null);

    /// <summary>
    /// Deletes a finished file from disk. The target must still match what aMule holds, or the call fails with a 409.
    /// </summary>
    public async Task DeleteSharedFileAsync(string hash, AmuleSharedConfirmedTarget target) =>
        await SendAsync<object>(HttpMethod.Delete, $"shared/{Uri.EscapeDataString(hash)}", null, new AmuleSharedDeleteRequest { ConfirmedTarget = target });

    private async Task<T?> SendAsync<T>(HttpMethod method, string path, string? query, object? body, bool authenticated = true)
    {
        (HttpStatusCode status, string responseBody) = await SendAsync(method, path, query, body, authenticated);

        return Deserialize<T>(method, path, status, responseBody);
    }

    /// <summary>
    /// Sends the request. A 401 gets one fresh login and one retry; the retry's answer is returned as is.
    /// </summary>
    private async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpMethod method, string path, string? query, object? body, bool authenticated = true)
    {
        string? token = authenticated ? await GetTokenAsync() : null;
        (HttpStatusCode status, string responseBody) = await SendOnceAsync(method, path, query, body, token);

        if (authenticated && status is HttpStatusCode.Unauthorized)
        {
            token = await RefreshTokenAsync(token);
            return await SendOnceAsync(method, path, query, body, token);
        }

        return (status, responseBody);
    }

    private static T? Deserialize<T>(HttpMethod method, string path, HttpStatusCode status, string responseBody)
    {
        if (!IsSuccess(status))
        {
            throw new AmuleClientException($"aMule request failed for {method} {path}: {DescribeFailure(status, responseBody)}");
        }

        if (string.IsNullOrWhiteSpace(responseBody))
        {
            return default;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(responseBody, CleanuparrJsonOptions.ExternalApiRead);
        }
        catch (JsonException exception)
        {
            throw new AmuleClientException($"failed to deserialize aMule response for {method} {path}: {Truncate(responseBody)}", exception);
        }
    }

    private async Task<string> GetTokenAsync()
    {
        AmuleSession? session = GetValidSession();

        if (session is not null)
        {
            return session.Token;
        }

        await _loginLock.WaitAsync();

        try
        {
            session = GetValidSession();

            if (session is not null)
            {
                return session.Token;
            }

            return await LoginCoreAsync();
        }
        finally
        {
            _loginLock.Release();
        }
    }

    private async Task<string> RefreshTokenAsync(string? rejectedToken)
    {
        await _loginLock.WaitAsync();

        try
        {
            // Another caller may have logged in while this one waited.
            AmuleSession? session = GetValidSession();

            if (session is not null && session.Token != rejectedToken)
            {
                return session.Token;
            }

            return await LoginCoreAsync();
        }
        finally
        {
            _loginLock.Release();
        }
    }

    private AmuleSession? GetValidSession()
    {
        AmuleSession? session = _session;

        return session is not null && _timeProvider.GetUtcNow() < session.ExpiresAt - TokenExpiryMargin ? session : null;
    }

    private async Task<string> LoginCoreAsync()
    {
        (HttpStatusCode status, string responseBody) = await SendOnceAsync(
            HttpMethod.Post,
            "auth/login",
            "include_token=true",
            new AmuleLoginRequest { Password = _config.Password ?? string.Empty },
            null);

        if (status is HttpStatusCode.NotFound)
        {
            throw new AmuleClientException("aMule login failed: the amuleapi REST API was not found. aMule 3.2.0+ with amuleapi is required");
        }

        AmuleLoginResponse? login = Deserialize<AmuleLoginResponse>(HttpMethod.Post, "auth/login", status, responseBody);

        if (string.IsNullOrEmpty(login?.Token))
        {
            throw new AmuleClientException("aMule login failed: the response held no token");
        }

        if (string.Equals(login.Role, "guest", StringComparison.OrdinalIgnoreCase))
        {
            throw new AmuleClientException("aMule login failed: the password gave the read-only guest role, the admin password is required");
        }

        // One reference, so a reader never sees a new token with the old expiry.
        // An expiry that is not a date in seconds counts as expired, so the next call logs in again.
        DateTimeOffset expiresAt = login.ExpiresAt > 0
            ? UnixTime.FromUnixTimeSecondsOrNull(login.ExpiresAt) ?? _timeProvider.GetUtcNow()
            : _timeProvider.GetUtcNow().AddHours(1);

        _session = new AmuleSession(login.Token, expiresAt);

        return login.Token;
    }

    private async Task<(HttpStatusCode Status, string Body)> SendOnceAsync(HttpMethod method, string path, string? query, object? body, string? token)
    {
        using HttpRequestMessage request = new(method, BuildUri(path, query));

        if (token is not null)
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        }

        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body, body.GetType(), CleanuparrJsonOptions.Outbound), Encoding.UTF8, "application/json");
        }

        try
        {
            using HttpResponseMessage response = await _httpClient.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }
        catch (HttpRequestException exception)
        {
            throw new AmuleClientException($"aMule request failed for {method} {path}: {exception.Message}", exception);
        }
        catch (TaskCanceledException exception)
        {
            // no CancellationToken is passed in, so this is always the HttpClient timeout firing.
            throw new AmuleClientException($"aMule request failed for {method} {path}: {exception.Message}", exception);
        }
    }

    private Uri BuildUri(string path, string? query)
    {
        UriBuilder uriBuilder = new(_config.Url);
        uriBuilder.Path = $"{uriBuilder.Path.TrimEnd('/')}/api/v1/{path}";
        uriBuilder.Query = query ?? string.Empty;
        return uriBuilder.Uri;
    }

    private static bool IsSuccess(HttpStatusCode status) => (int)status is >= 200 and < 300;

    private static string DescribeFailure(HttpStatusCode status, string responseBody)
    {
        try
        {
            AmuleError? error = JsonSerializer.Deserialize<AmuleErrorResponse>(responseBody, CleanuparrJsonOptions.ExternalApiRead)?.Error;

            if (error is not null)
            {
                return $"{(int)status} {error.Code}: {error.Message}";
            }
        }
        catch (JsonException)
        {
            // not an amuleapi error body, so the raw text is reported below
        }

        return $"{(int)status} {Truncate(responseBody)}";
    }

    private static string Truncate(string text) => text.Length > 2000 ? text[..2000] : text;
}
