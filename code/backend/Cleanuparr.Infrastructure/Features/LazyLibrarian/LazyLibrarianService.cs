using System.Text.Json;
using Cleanuparr.Domain.Entities.LazyLibrarian;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Infrastructure.Json;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Cleanuparr.Shared.Helpers;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.LazyLibrarian;

public sealed class LazyLibrarianService : ILazyLibrarianService
{
    private const string AudioBookLibrary = "AudioBook";

    private readonly ILogger<LazyLibrarianService> _logger;
    private readonly HttpClient _httpClient;
    private readonly IDryRunInterceptor _dryRunInterceptor;

    public LazyLibrarianService(
        ILogger<LazyLibrarianService> logger,
        IHttpClientFactory httpClientFactory,
        IDryRunInterceptor dryRunInterceptor
    )
    {
        _logger = logger;
        _httpClient = httpClientFactory.CreateClient(Constants.HttpClientWithRetryName);
        _dryRunInterceptor = dryRunInterceptor;
    }

    public async Task<IReadOnlyList<LazyLibrarianQueueItem>> GetQueueAsync(ArrInstance instance, CancellationToken cancellationToken = default)
    {
        List<LazyLibrarianWantedRecord> rows = await GetHistoryAsync(instance, cancellationToken);
        HashSet<string> adoptedHashes = FindAdoptedHashes(rows);

        // A shared download resets every book on it, and strikes once.
        return rows
            .Where(IsActionableBook)
            .GroupBy(row => row.DownloadId!, StringComparer.OrdinalIgnoreCase)
            .Select(group => new LazyLibrarianQueueItem
            {
                DownloadId = group.Key,
                Title = group.First().Title ?? string.Empty,
                Books = group
                    .Select(row => new LazyLibrarianBookRef
                    {
                        BookId = row.BookId!,
                        Library = row.Library,
                    })
                    .DistinctBy(book => (book.BookId, book.Library))
                    .ToList(),
                Source = group.First().Source,
                Origin = adoptedHashes.Contains(group.Key)
                    ? LazyLibrarianOrigin.Adopted
                    : LazyLibrarianOrigin.New,
            })
            .ToList();
    }

    public async Task<IReadOnlyList<string>> GetClaimedHashesAsync(ArrInstance instance, CancellationToken cancellationToken = default)
    {
        List<LazyLibrarianWantedRecord> rows = await GetHistoryAsync(instance, cancellationToken);

        return rows
            .Where(IsQueryableSnatch)
            .Select(row => row.DownloadId!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<LazyLibrarianDownloadProgress?> GetDownloadProgressAsync(ArrInstance instance, LazyLibrarianQueueItem item)
    {
        Uri uri = BuildApiUri(
            instance,
            "getDownloadProgress",
            ("source", item.Source.ToWireValue()),
            ("downloadid", item.DownloadId)
        );

        using HttpRequestMessage request = new(HttpMethod.Get, uri);
        using HttpResponseMessage response = await _httpClient.SendAsync(request);

        response.EnsureSuccessStatusCode();

        string body = await response.Content.ReadAsStringAsync();

        EnsureNoApiError(body, instance, "download progress");

        LazyLibrarianDownloadProgressResponse? progress =
            JsonSerializer.Deserialize<LazyLibrarianDownloadProgressResponse>(body, CleanuparrJsonOptions.ExternalApiRead);

        return progress?.Data;
    }

    public async Task<bool> ResetItemAsync(ArrInstance instance, LazyLibrarianQueueItem item)
    {
        bool allSent = item.Books.Count > 0;

        foreach (LazyLibrarianBookRef book in item.Books)
        {
            Uri uri = book.IsAudioBook
                ? BuildApiUri(instance, "queueBook", ("id", book.BookId), ("type", AudioBookLibrary))
                : BuildApiUri(instance, "queueBook", ("id", book.BookId));

            bool sent = await SendCommandAsync(instance, uri, "queue item reset", item.Title);
            allSent &= sent;
        }

        return allSent;
    }

    public async Task TriggerSearchAsync(ArrInstance instance, LazyLibrarianQueueItem item)
    {
        foreach (LazyLibrarianBookRef book in item.Books)
        {
            Uri uri = BuildApiUri(instance, "searchBook", ("id", book.BookId));

            await SendCommandAsync(instance, uri, "book search", item.Title);
        }
    }

    public async Task HealthCheckAsync(ArrInstance instance)
    {
        Uri uri = BuildApiUri(instance, "getVersion");

        using HttpRequestMessage request = new(HttpMethod.Get, uri);
        using HttpResponseMessage response = await _httpClient.SendAsync(request);

        response.EnsureSuccessStatusCode();

        string body = await response.Content.ReadAsStringAsync();

        EnsureNoApiError(body, instance, "connection test");

        LazyLibrarianApiResponse? version =
            JsonSerializer.Deserialize<LazyLibrarianApiResponse>(body, CleanuparrJsonOptions.ExternalApiRead);

        if (version?.Success is not true)
        {
            throw new LazyLibrarianException($"unrecognized version response | {instance.Url}");
        }

        _logger.LogDebug("Connection test successful for {Url}", instance.Url);
    }

    private async Task<List<LazyLibrarianWantedRecord>> GetHistoryAsync(ArrInstance instance, CancellationToken cancellationToken)
    {
        Uri uri = BuildApiUri(instance, "getHistory");

        using HttpRequestMessage request = new(HttpMethod.Get, uri);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).WaitAsync(cancellationToken);

        try
        {
            response.EnsureSuccessStatusCode();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "queue list failed | {Url}", instance.Url);
            throw;
        }

        string body = await response.Content.ReadAsStringAsync().WaitAsync(cancellationToken);

        EnsureNoApiError(body, instance, "queue list");

        if (!body.TrimStart().StartsWith('['))
        {
            throw new LazyLibrarianException($"unrecognized queue list response | {instance.Url}");
        }

        List<LazyLibrarianWantedRecord>? rows =
            JsonSerializer.Deserialize<List<LazyLibrarianWantedRecord>>(body, CleanuparrJsonOptions.ExternalApiRead);

        if (rows is null)
        {
            throw new LazyLibrarianException($"unrecognized queue list response | {instance.Url}");
        }

        return rows;
    }

    /// <returns>True when the request was sent, false when dry run skipped it.</returns>
    private async Task<bool> SendCommandAsync(ArrInstance instance, Uri uri, string context, string title)
    {
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, uri);

            HttpResponseMessage? response = await _dryRunInterceptor.InterceptAsync(() => SendAsync(request));

            if (response is null)
            {
                return false;
            }

            try
            {
                await EnsureCommandAcceptedAsync(response, instance, context);
            }
            finally
            {
                response.Dispose();
            }

            return true;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "{Context} failed | {Url} | {Title}", context, instance.Url, title);
            throw;
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
    {
        HttpResponseMessage response = await _httpClient.SendAsync(request);
        response.EnsureSuccessStatusCode();

        return response;
    }

    /// <summary>
    /// LazyLibrarian judges the group sharing a DownloadId, not the row.
    /// </summary>
    private static HashSet<string> FindAdoptedHashes(List<LazyLibrarianWantedRecord> rows)
    {
        return rows
            .Where(row => !string.IsNullOrEmpty(row.DownloadId))
            .Where(row => row.Origin is not LazyLibrarianOrigin.New)
            .Select(row => row.DownloadId!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The snatch went to a client Cleanuparr can query (a torrent client for torrents, SABnzbd for NZBs).
    /// </summary>
    private static bool IsQueryableSnatch(LazyLibrarianWantedRecord row)
    {
        if (row.Status is not LazyLibrarianStatus.Snatched)
        {
            return false;
        }

        if (string.IsNullOrEmpty(row.DownloadId))
        {
            return false;
        }

        return row.Source.ClientType() switch
        {
            DownloadClientType.Torrent => row.Mode is LazyLibrarianDownloadMode.Torrent
                or LazyLibrarianDownloadMode.Torznab
                or LazyLibrarianDownloadMode.Magnet,
            DownloadClientType.Usenet => row.Mode is LazyLibrarianDownloadMode.Nzb,
            _ => false,
        };
    }

    private static bool IsActionableBook(LazyLibrarianWantedRecord row)
    {
        if (!IsQueryableSnatch(row))
        {
            return false;
        }

        if (string.IsNullOrEmpty(row.BookId))
        {
            return false;
        }

        // A magazine BookID is a title and a comic BookID carries an issue key.
        // The book commands reject both.
        if (row.Library is not (BookLibrary.EBook or BookLibrary.AudioBook))
        {
            return false;
        }

        // A legacy row that was never matched to a book.
        return !string.Equals(row.BookId, "unknown", StringComparison.OrdinalIgnoreCase);
    }

    private static Uri BuildApiUri(ArrInstance instance, string command, params (string Key, string Value)[] extraParameters)
    {
        UriBuilder uriBuilder = new(instance.Url);
        uriBuilder.Path = $"{uriBuilder.Path.TrimEnd('/')}/api";

        List<string> parts =
        [
            $"apikey={Uri.EscapeDataString(instance.ApiKey)}",
            $"cmd={Uri.EscapeDataString(command)}",
        ];

        foreach ((string key, string value) in extraParameters)
        {
            parts.Add($"{Uri.EscapeDataString(key)}={Uri.EscapeDataString(value)}");
        }

        uriBuilder.Query = string.Join("&", parts);

        return uriBuilder.Uri;
    }

    /// <summary>
    /// LazyLibrarian answers HTTP 200 for a rejected command, so the body is the only signal.
    /// </summary>
    private static void EnsureNoApiError(string body, ArrInstance instance, string context)
    {
        string trimmed = body.TrimStart();

        // A command answers with a bare string and the queue with an array.
        // Only an object can carry the error envelope.
        if (!trimmed.StartsWith('{'))
        {
            return;
        }

        LazyLibrarianApiResponse? error =
            JsonSerializer.Deserialize<LazyLibrarianApiResponse>(trimmed, CleanuparrJsonOptions.ExternalApiRead);

        if (error?.Success is false)
        {
            throw new LazyLibrarianException($"{context} failed | {instance.Url} | {error.Error?.Message ?? "unknown error"}");
        }
    }

    /// <summary>
    /// An unknown book id answers "Invalid id" and a read-only key is refused, both with HTTP 200.
    /// </summary>
    private async Task EnsureCommandAcceptedAsync(HttpResponseMessage response, ArrInstance instance, string context)
    {
        string body = (await response.Content.ReadAsStringAsync()).Trim();

        EnsureNoApiError(body, instance, context);

        if (string.Equals(body, "OK", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // The body can echo the request URI, which carries the api key.
        string redacted = body.Replace(instance.ApiKey, "***", StringComparison.OrdinalIgnoreCase);

        _logger.LogError("{Context} was refused | {Url} | {Body}", context, instance.Url, redacted);

        throw new LazyLibrarianException($"{context} failed | {instance.Url}");
    }
}
