namespace Cleanuparr.Api.Extensions;

public static class HttpRequestExtensions
{
    /// <summary>
    /// The addresses the UI dev server runs on.
    /// </summary>
    public static readonly string[] DevServerOrigins = ["http://localhost:4200", "http://127.0.0.1:4200"];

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
    /// Returns the host of the other site whose page sent this request, or <c>null</c> when no other site sent it.
    /// Page scripts cannot change the headers read here.
    /// </summary>
    /// <param name="request">The request to check.</param>
    /// <param name="allowDevServer">Whether the UI dev server counts as the own site.</param>
    public static string? GetOtherSite(this HttpRequest request, bool allowDevServer)
    {
        string fetchSite = request.Headers["Sec-Fetch-Site"].ToString();
        if (fetchSite is "same-origin" or "none")
        {
            return null;
        }

        // Browsers send no Origin with a same-site GET, and no Sec-Fetch-Site over plain HTTP
        string source = request.Headers.Origin.ToString();
        if (string.IsNullOrEmpty(source))
        {
            source = request.Headers.Referer.ToString();
        }

        if (string.IsNullOrEmpty(source) && string.IsNullOrEmpty(fetchSite))
        {
            return null;
        }

        if (!Uri.TryCreate(source, UriKind.Absolute, out Uri? sourceUri))
        {
            return "unknown";
        }

        if (allowDevServer && DevServerOrigins.Contains(sourceUri.GetLeftPart(UriPartial.Authority)))
        {
            return null;
        }

        if (fetchSite is "cross-site")
        {
            return sourceUri.Host;
        }

        // Another site cannot add X-Forwarded-Host, so it is safe to read from any peer
        bool isOwnSite = request.Headers["X-Forwarded-Host"]
            .ToString()
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(host => new HostString(host))
            .Append(request.Host)
            .Any(host => IsSameHost(host, sourceUri));

        return isOwnSite ? null : sourceUri.Host;
    }

    private static bool IsSameHost(HostString host, Uri source)
    {
        // Some proxies drop the port
        return string.Equals(host.Host, source.Host, StringComparison.OrdinalIgnoreCase)
            && (host.Port is null || host.Port == source.Port);
    }
}
