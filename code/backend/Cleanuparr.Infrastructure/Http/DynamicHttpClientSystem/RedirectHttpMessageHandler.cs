using System.Net;

namespace Cleanuparr.Infrastructure.Http.DynamicHttpClientSystem;

/// <summary>
/// Follows redirects while dropping credentials and custom headers when the target origin changes.
/// </summary>
public sealed class RedirectHttpMessageHandler : DelegatingHandler
{
    private const int MaxRedirects = 50;

    private static readonly HashSet<string> RetainedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Accept",
        "Accept-Encoding",
        "Accept-Language",
        "User-Agent",
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpRequestMessage currentRequest = request;
        int redirectCount = 0;

        while (true)
        {
            HttpResponseMessage response = await base.SendAsync(currentRequest, cancellationToken);
            response.RequestMessage ??= currentRequest;

            if (!IsRedirect(response.StatusCode) || response.Headers.Location is null)
            {
                return response;
            }

            Uri currentUri = currentRequest.RequestUri
                ?? throw new InvalidOperationException("Redirects require an absolute request URI.");
            Uri location = response.Headers.Location;
            Uri nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);

            if (string.IsNullOrEmpty(nextUri.Fragment) && !string.IsNullOrEmpty(currentUri.Fragment))
            {
                nextUri = new Uri(nextUri.GetLeftPart(UriPartial.Query) + currentUri.Fragment);
            }

            if (nextUri.Scheme != Uri.UriSchemeHttp && nextUri.Scheme != Uri.UriSchemeHttps)
            {
                return response;
            }

            if (currentUri.Scheme == Uri.UriSchemeHttps && nextUri.Scheme == Uri.UriSchemeHttp)
            {
                return response;
            }

            if (redirectCount >= MaxRedirects)
            {
                return response;
            }

            HttpRequestMessage nextRequest;
            try
            {
                (HttpMethod method, bool dropContent) = ResolveMethod(response.StatusCode, currentRequest.Method);
                bool dropHeaders = ShouldDropHeaders(currentUri, nextUri);
                nextRequest = CreateRedirectRequest(currentRequest, nextUri, method, dropContent, dropHeaders);
            }
            catch
            {
                response.Dispose();
                throw;
            }

            response.Dispose();
            redirectCount++;
            currentRequest = nextRequest;
        }
    }

    private static bool IsRedirect(HttpStatusCode statusCode) => statusCode is
        HttpStatusCode.MultipleChoices or
        HttpStatusCode.MovedPermanently or
        HttpStatusCode.Found or
        HttpStatusCode.SeeOther or
        HttpStatusCode.TemporaryRedirect or
        HttpStatusCode.PermanentRedirect;

    private static (HttpMethod Method, bool DropContent) ResolveMethod(HttpStatusCode statusCode, HttpMethod method)
    {
        if (statusCode is HttpStatusCode.MultipleChoices or HttpStatusCode.MovedPermanently or HttpStatusCode.Found)
        {
            return IsMethod(method, HttpMethod.Post) ? (HttpMethod.Get, true) : (method, false);
        }

        if (statusCode == HttpStatusCode.SeeOther)
        {
            return IsMethod(method, HttpMethod.Get) || IsMethod(method, HttpMethod.Head)
                ? (method, false)
                : (HttpMethod.Get, true);
        }

        return (method, false);
    }

    private static bool IsMethod(HttpMethod method, HttpMethod expected) =>
        string.Equals(method.Method, expected.Method, StringComparison.OrdinalIgnoreCase);

    private static bool ShouldDropHeaders(Uri currentUri, Uri nextUri)
    {
        bool sameHost = string.Equals(currentUri.Host, nextUri.Host, StringComparison.OrdinalIgnoreCase);

        // Same-host http to https usually changes the port behind a reverse proxy.
        if (sameHost && currentUri.Scheme == Uri.UriSchemeHttp && nextUri.Scheme == Uri.UriSchemeHttps)
        {
            return false;
        }

        return !sameHost
            || currentUri.Port != nextUri.Port
            || !string.Equals(currentUri.Scheme, nextUri.Scheme, StringComparison.OrdinalIgnoreCase);
    }

    private static HttpRequestMessage CreateRedirectRequest(
        HttpRequestMessage currentRequest,
        Uri nextUri,
        HttpMethod method,
        bool dropContent,
        bool dropHeaders)
    {
        HttpRequestMessage nextRequest = new(method, nextUri)
        {
            Version = currentRequest.Version,
            VersionPolicy = currentRequest.VersionPolicy,
        };

        if (!dropContent)
        {
            nextRequest.Content = currentRequest.Content;
        }

        foreach (KeyValuePair<string, object?> option in currentRequest.Options)
        {
            ((IDictionary<string, object?>)nextRequest.Options)[option.Key] = option.Value;
        }

        foreach (KeyValuePair<string, IEnumerable<string>> header in currentRequest.Headers)
        {
            if (string.Equals(header.Key, "Authorization", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (dropHeaders && !RetainedHeaders.Contains(header.Key))
            {
                continue;
            }

            nextRequest.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        return nextRequest;
    }
}
