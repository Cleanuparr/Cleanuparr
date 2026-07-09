using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Cleanuparr.StressTests.Driver;

public sealed class AppApiClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;

    public AppApiClient(HttpClient http)
    {
        _http = http;
    }

    public async Task WaitForHealthAsync(TimeSpan timeout)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                HttpResponseMessage res = await _http.GetAsync("/health");
                if (res.IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
            }

            await Task.Delay(TimeSpan.FromSeconds(2));
        }

        throw new TimeoutException($"App did not become healthy within {timeout}");
    }

    public async Task EnsureAdminAsync(string user, string pass)
    {
        HttpResponseMessage account = await _http.PostAsJsonAsync(
            "/api/auth/setup/account",
            new { username = user, password = pass },
            JsonOptions);
        if (!account.IsSuccessStatusCode
            && account.StatusCode is not System.Net.HttpStatusCode.Conflict
            && account.StatusCode is not System.Net.HttpStatusCode.Forbidden)
        {
            throw new InvalidOperationException($"setup/account failed: {(int)account.StatusCode}");
        }

        HttpResponseMessage complete = await _http.PostAsync("/api/auth/setup/complete", null);
        if (!complete.IsSuccessStatusCode
            && complete.StatusCode is not System.Net.HttpStatusCode.Conflict
            && complete.StatusCode is not System.Net.HttpStatusCode.Forbidden)
        {
            throw new InvalidOperationException($"setup/complete failed: {(int)complete.StatusCode}");
        }
    }

    public async Task<string> LoginAsync(string user, string pass)
    {
        HttpResponseMessage res = await _http.PostAsJsonAsync(
            "/api/auth/login",
            new { username = user, password = pass },
            JsonOptions);
        res.EnsureSuccessStatusCode();

        JsonDocument doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        string token = doc.RootElement.GetProperty("tokens").GetProperty("accessToken").GetString()
            ?? throw new InvalidOperationException("login response missing accessToken");

        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return token;
    }

    public async Task<Guid> CreateArrInstanceAsync(string type, string name, string url, string apiKey, float version)
    {
        HttpResponseMessage create = await _http.PostAsJsonAsync(
            $"/api/configuration/{type}/instances",
            new { enabled = true, name, url, apiKey, version },
            JsonOptions);
        if (!create.IsSuccessStatusCode)
        {
            string body = await create.Content.ReadAsStringAsync();
            throw new InvalidOperationException($"create {type} instance failed: {(int)create.StatusCode} {body}");
        }

        HttpResponseMessage config = await _http.GetAsync($"/api/configuration/{type}");
        config.EnsureSuccessStatusCode();
        JsonDocument doc = JsonDocument.Parse(await config.Content.ReadAsStringAsync());

        foreach (JsonElement instance in doc.RootElement.GetProperty("instances").EnumerateArray())
        {
            if (instance.GetProperty("name").GetString() == name)
            {
                return instance.GetProperty("id").GetGuid();
            }
        }

        throw new InvalidOperationException($"created {type} instance '{name}' not found in config");
    }

    public async Task UpdateSeekerConfigAsync(object request)
    {
        HttpResponseMessage res = await _http.PutAsJsonAsync("/api/configuration/seeker", request, JsonOptions);
        if (!res.IsSuccessStatusCode)
        {
            string body = await res.Content.ReadAsStringAsync();
            throw new InvalidOperationException($"update seeker config failed: {(int)res.StatusCode} {body}");
        }
    }

    public async Task TriggerJobAsync(string jobType)
    {
        HttpResponseMessage res = await _http.PostAsync($"/api/jobs/{jobType}/trigger", null);
        if (!res.IsSuccessStatusCode)
        {
            string body = await res.Content.ReadAsStringAsync();
            throw new InvalidOperationException($"trigger {jobType} failed: {(int)res.StatusCode} {body}");
        }
    }

    public async Task<string> GetJobStatusAsync(string jobType)
    {
        HttpResponseMessage res = await _http.GetAsync($"/api/jobs/{jobType}");
        res.EnsureSuccessStatusCode();
        JsonDocument doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("status").GetString() ?? "Unknown";
    }
}
