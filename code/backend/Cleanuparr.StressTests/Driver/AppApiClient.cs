using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cleanuparr.Domain.Enums;

namespace Cleanuparr.StressTests.Driver;

public sealed class AppApiClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;

    public AppApiClient(HttpClient http)
    {
        _http = http;
    }

    public async Task<DateTimeOffset> WaitForHealthAsync(TimeSpan timeout, int pollIntervalMs = 2000)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + timeout;
        while (true)
        {
            TimeSpan remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            try
            {
                using CancellationTokenSource attempt = new(remaining);
                using HttpResponseMessage res = await _http.GetAsync("/health", attempt.Token);
                if (res.IsSuccessStatusCode)
                {
                    return DateTimeOffset.UtcNow;
                }
            }
            catch (HttpRequestException)
            {
                // app not ready yet, retry until the deadline
            }
            catch (TaskCanceledException)
            {
                // slow answer, the deadline check above decides whether to retry
            }

            remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            TimeSpan delay = remaining < TimeSpan.FromMilliseconds(pollIntervalMs)
                ? remaining
                : TimeSpan.FromMilliseconds(pollIntervalMs);
            await Task.Delay(delay);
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

        HttpResponseMessage create = await _http.PostAsJsonAsync(
            $"/api/configuration/{type}/instances",
            new { enabled = true, name, url, apiKey, version },
            JsonOptions);
        if (!create.IsSuccessStatusCode)
        {
            string body = await create.Content.ReadAsStringAsync();
            throw new InvalidOperationException($"create {type} instance failed: {(int)create.StatusCode} {body}");
        }

        config = await _http.GetAsync($"/api/configuration/{type}");
        config.EnsureSuccessStatusCode();
        doc = JsonDocument.Parse(await config.Content.ReadAsStringAsync());

        foreach (JsonElement instance in doc.RootElement.GetProperty("instances").EnumerateArray())
        {
            if (instance.GetProperty("name").GetString() == name)
            {
                return instance.GetProperty("id").GetGuid();
            }
        }

        throw new InvalidOperationException($"created {type} instance '{name}' not found in config");
    }

    public async Task<Guid> EnsureDownloadClientAsync(
        string name,
        string url,
        DownloadClientTypeName client,
        string? downloadDirectorySource = null,
        string? downloadDirectoryTarget = null)
    {
        JsonNode config = await SendJsonAsync(HttpMethod.Get, "/api/configuration/download_client", null, "get download clients");
        if (config["clients"] is JsonArray clients)
        {
            foreach (JsonNode? existing in clients)
            {
                if (existing?["name"]?.GetValue<string>() == name)
                {
                    return existing["id"]!.GetValue<Guid>();
                }
            }
        }

        string host = client == DownloadClientTypeName.rTorrent
            ? $"{url.TrimEnd('/')}/RPC2"
            : url;
        string? username = client is DownloadClientTypeName.qBittorrent
            or DownloadClientTypeName.Transmission
            or DownloadClientTypeName.uTorrent
            or DownloadClientTypeName.rTorrent
            ? "stress"
            : null;
        string? password = client == DownloadClientTypeName.Sabnzbd ? null : "stress";
        string? apiKey = client == DownloadClientTypeName.Sabnzbd ? "stress" : null;

        JsonNode created = await SendJsonAsync(
            HttpMethod.Post,
            "/api/configuration/download_client",
            new
            {
                enabled = true,
                name,
                typeName = client.ToString(),
                host,
                username,
                password,
                apiKey,
                externalUrl = (string?)null,
                downloadDirectorySource,
                downloadDirectoryTarget,
                useFloodTags = false,
            },
            "create download client");
        return created["id"]!.GetValue<Guid>();
    }

    public async Task UpdateHistoryRetentionDaysAsync(int days)
    {
        JsonNode config = await SendJsonAsync(HttpMethod.Get, "/api/configuration/general", null, "get general config");
        config["historyRetentionDays"] = days;
        await SendJsonAsync(HttpMethod.Put, "/api/configuration/general", config, "update general config");
    }

    public async Task<string> UpdateLogLevelAsync(string level)
    {
        JsonNode config = await SendJsonAsync(HttpMethod.Get, "/api/configuration/general", null, "get general config");
        if (config["log"] is not JsonObject log)
        {
            throw new InvalidOperationException("general config is missing log settings");
        }

        log["level"] = level;
        await SendJsonAsync(HttpMethod.Put, "/api/configuration/general", config, "update general config");
        JsonNode updated = await SendJsonAsync(HttpMethod.Get, "/api/configuration/general", null, "get general config");
        return updated["log"]?["level"]?.GetValue<string>() ?? level;
    }

    public async Task UpdateQueueCleanerConfigAsync(bool enabled, string cronExpression)
    {
        await SendJsonAsync(
            HttpMethod.Put,
            "/api/configuration/queue_cleaner",
            new
            {
                enabled,
                cronExpression,
                useAdvancedScheduling = false,
                failedImport = new { },
                downloadingMetadataMaxStrikes = 0,
                errored = new { },
                processNoContentId = false,
                ignoredDownloads = Array.Empty<string>(),
            },
            "update queue cleaner config");
    }

    public async Task UpdateDownloadCleanerConfigAsync(bool enabled = true, string cronExpression = "0 0 */6 * * ?")
    {
        await SendJsonAsync(
            HttpMethod.Put,
            "/api/configuration/download_cleaner",
            new
            {
                enabled,
                cronExpression,
                useAdvancedScheduling = false,
                ignoredDownloads = Array.Empty<string>(),
            },
            "update download cleaner config");
    }

    public async Task UpdateMalwareBlockerConfigAsync(
        string blocklistUrl,
        bool enabled = true,
        string cronExpression = "0 0 */6 * * ?")
    {
        object disabled = new { enabled = false, blocklistType = "Blacklist", blocklistPath = (string?)null };
        await SendJsonAsync(
            HttpMethod.Put,
            "/api/configuration/malware_blocker",
            new
            {
                enabled,
                cronExpression,
                useAdvancedScheduling = false,
                ignorePrivate = false,
                deletePrivate = false,
                processNoContentId = false,
                deleteIfAnyFileBlocked = true,
                sonarr = new { enabled, blocklistType = "Blacklist", blocklistPath = blocklistUrl },
                radarr = disabled,
                lidarr = disabled,
                readarr = disabled,
                whisparr = disabled,
                sportarr = disabled,
                lazyLibrarian = disabled,
                chaptarr = disabled,
                ignoredDownloads = Array.Empty<string>(),
            },
            "update malware blocker config");
    }

    public async Task UpdateBlacklistSyncConfigAsync(bool enabled)
    {
        await SendJsonAsync(
            HttpMethod.Put,
            "/api/configuration/blacklist_sync",
            new { enabled, blacklistPath = (string?)null },
            "update blacklist sync config");
    }

    public async Task UpdateOrphanedFilesConfigAsync(
        Guid clientId,
        IReadOnlyList<string> scanDirectories,
        string orphanedDirectory,
        int minFileAgeHours = 0)
    {
        await SendJsonAsync(
            HttpMethod.Put,
            $"/api/orphaned-files-config/{clientId}",
            new
            {
                enabled = true,
                scanDirectories,
                orphanedDirectory,
                excludePatterns = Array.Empty<string>(),
                minFileAgeHours,
                purgeAfterHours = (int?)null,
            },
            "update orphaned files config");
    }

    public async Task UpdateUnlinkedConfigAsync(
        Guid clientId,
        IReadOnlyList<string> categories,
        string targetCategory,
        bool enabled = true)
    {
        await SendJsonAsync(
            HttpMethod.Put,
            $"/api/unlinked-config/{clientId}",
            new
            {
                enabled,
                targetCategory,
                useTag = false,
                recheckHardLinksBeforeCleanup = false,
                ignoredRootDirs = Array.Empty<string>(),
                categories,
            },
            "update unlinked config");
    }

    public async Task SetAllJobsDisabledAsync()
    {
        await UpdateQueueCleanerConfigAsync(false, "0 0/5 * * * ?");
        object disabledBlocklist = new { enabled = false, blocklistType = "Blacklist", blocklistPath = (string?)null };
        await SendJsonAsync(
            HttpMethod.Put,
            "/api/configuration/malware_blocker",
            new
            {
                enabled = false,
                cronExpression = "0/5 * * * * ?",
                useAdvancedScheduling = false,
                ignorePrivate = false,
                deletePrivate = false,
                processNoContentId = false,
                deleteIfAnyFileBlocked = true,
                sonarr = disabledBlocklist,
                radarr = disabledBlocklist,
                lidarr = disabledBlocklist,
                readarr = disabledBlocklist,
                whisparr = disabledBlocklist,
                sportarr = disabledBlocklist,
                lazyLibrarian = disabledBlocklist,
                chaptarr = disabledBlocklist,
                ignoredDownloads = Array.Empty<string>(),
            },
            "disable malware blocker");
        await UpdateDownloadCleanerConfigAsync(false, "0 0 * * * ?");
        await UpdateBlacklistSyncConfigAsync(false);
        await UpdateSeekerConfigAsync(new
        {
            searchEnabled = false,
            searchInterval = 360,
            proactiveSearchEnabled = false,
            selectionStrategy = "BalancedWeighted",
            useRoundRobin = true,
            postReleaseGraceHours = 0,
            quietHoursEnabled = false,
            instances = Array.Empty<object>(),
        });
    }

    public async Task EnsureStallRuleAsync(string name, int maxStrikes)
    {
        object payload = new
        {
            name,
            enabled = true,
            maxStrikes,
            privacyType = "Public",
            contentType = "All",
            minCompletionPercentage = 0,
            maxCompletionPercentage = 100,
            deletePrivateTorrentsFromClient = false,
            changeCategory = false,
            resetStrikesOnProgress = false,
            minimumProgress = (string?)null,
        };
        await UpsertNamedAsync("/api/queue-rules/stall", "stall rule", name, payload);
    }

    public async Task EnsureSlowRuleAsync(string name, int maxStrikes, string minSpeed)
    {
        object payload = new
        {
            name,
            enabled = true,
            maxStrikes,
            privacyType = "Public",
            contentType = "All",
            minCompletionPercentage = 0,
            maxCompletionPercentage = 100,
            deletePrivateTorrentsFromClient = false,
            changeCategory = false,
            resetStrikesOnProgress = false,
            minSpeed,
            maxTimeHours = 0,
            ignoreAboveSize = (string?)null,
            ignoreWhileAltSpeedActive = false,
        };
        await UpsertNamedAsync("/api/queue-rules/slow", "slow rule", name, payload);
    }

    public async Task EnsureSeedingRuleAsync(Guid clientId, string name, object payload)
    {
        await UpsertNamedAsync(
            $"/api/seeding-rules/{clientId}",
            "seeding rule",
            name,
            payload,
            id => $"/api/seeding-rules/{id}");
    }

    public async Task<JsonNode> GetJsonAsync(string path)
    {
        return await SendJsonAsync(HttpMethod.Get, path, null, $"get {path}");
    }

    public async Task<int> GetStatusCodeAsync(string path)
    {
        using HttpResponseMessage response = await _http.GetAsync(path);
        return (int)response.StatusCode;
    }

    private async Task UpsertNamedAsync(
        string collectionPath,
        string description,
        string name,
        object payload,
        Func<Guid, string>? updatePath = null)
    {
        JsonNode existing = await SendJsonAsync(HttpMethod.Get, collectionPath, null, $"get {description}s");
        if (existing is JsonArray array)
        {
            foreach (JsonNode? item in array)
            {
                if (item?["name"]?.GetValue<string>() == name)
                {
                    Guid id = item["id"]!.GetValue<Guid>();
                    string path = updatePath is null ? $"{collectionPath}/{id}" : updatePath(id);
                    await SendJsonAsync(HttpMethod.Put, path, payload, $"update {description}");
                    return;
                }
            }
        }

        await SendJsonAsync(HttpMethod.Post, collectionPath, payload, $"create {description}");
    }

    private async Task<JsonNode> SendJsonAsync(HttpMethod method, string path, object? body, string description)
    {
        using HttpRequestMessage request = new(method, path);
        if (body is not null)
        {
            string json = JsonSerializer.Serialize(body, JsonOptions);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        using HttpResponseMessage response = await _http.SendAsync(request);
        string text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"{description} failed: {(int)response.StatusCode} {text}");
        }

        return string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text)!;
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
