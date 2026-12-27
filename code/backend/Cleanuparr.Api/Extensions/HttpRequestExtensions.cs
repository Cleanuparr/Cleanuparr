namespace Cleanuparr.Api.Extensions;

public static class HttpRequestExtensions
{
    /// <summary>
    /// Returns the request PathBase as a safe relative path.
    /// Rejects absolute URLs (e.g. "://" or "//") to prevent open redirect attacks.
    /// </summary>
    public static string GetSafeBasePath(this HttpRequest request)
    {
        var basePath = request.PathBase.Value?.TrimEnd('/') ?? "";
        if (basePath.Contains("://") || basePath.StartsWith("//"))
        {
            return "";
        }
        return basePath;
    }

    /// <summary>
    /// Returns the external base URL (scheme + host + basePath).
    /// TrustedForwardedHeadersMiddleware has already applied X-Forwarded-Proto and X-Forwarded-Host to <see cref="HttpRequest.Scheme"/> / <see cref="HttpRequest.Host"/>.
    /// </summary>
    public static string GetExternalBaseUrl(this HttpContext context)
    {
        var request = context.Request;
        var basePath = request.GetSafeBasePath();
        return $"{request.Scheme}://{request.Host}{basePath}";
    }

    /// <summary>
    /// Tells whether a browser sent this request from a page of another site.
    /// Page scripts cannot change the headers read here.
    /// Ports are ignored, because some proxies drop them from the Host header.
    /// </summary>
    public static bool IsFromOtherSite(this HttpRequest request)
    {
        string fetchSite = request.Headers["Sec-Fetch-Site"].ToString();
        if (fetchSite is "same-origin" or "none")
        {
            return false;
        }

        if (fetchSite is "cross-site")
        {
            return true;
        }

        // Browsers send no Origin with a same-site GET, and no Sec-Fetch-Site over plain HTTP
        string source = request.Headers.Origin.ToString();
        if (string.IsNullOrEmpty(source))
        {
            source = request.Headers.Referer.ToString();
        }

        if (string.IsNullOrEmpty(source))
        {
            return false;
        }

        if (!Uri.TryCreate(source, UriKind.Absolute, out Uri? sourceUri))
        {
            return true;
        }

        // Another site cannot add X-Forwarded-Host, so it is safe to read from any peer
        IEnumerable<string> ownHosts = request.Headers["X-Forwarded-Host"]
            .ToString()
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(host => new HostString(host).Host)
            .Append(request.Host.Host);

        return !ownHosts.Contains(sourceUri.Host, StringComparer.OrdinalIgnoreCase);
    }
}
