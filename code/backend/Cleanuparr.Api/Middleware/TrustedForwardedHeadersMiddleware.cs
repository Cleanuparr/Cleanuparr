using System.Net;
using Cleanuparr.Api.Auth;
using Cleanuparr.Infrastructure.Extensions;
using Cleanuparr.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Primitives;

namespace Cleanuparr.Api.Middleware;

/// <summary>
/// Mirrors ASP.NET Core's <see cref="Microsoft.AspNetCore.HttpOverrides.ForwardedHeadersMiddleware"/> but reads the trusted-network set from
/// <c>AuthConfig</c> dynamically per request, so admins can toggle <c>TrustForwardedHeaders</c> / <c>TrustedNetworks</c> without restarting the app.
/// Walks <c>X-Forwarded-For</c> right-to-left, popping entries contributed by trusted hops, and stops at the first untrusted entry
/// which becomes the new <see cref="HttpContext.Connection"/>.<see cref="ConnectionInfo.RemoteIpAddress"/>.
/// Repeated <c>X-Forwarded-For</c> lines form one chain.
/// When a trusted peer sends the header but no client address can be read from it, the remote IP becomes <c>null</c>.
/// </summary>
public class TrustedForwardedHeadersMiddleware
{
    private readonly RequestDelegate _next;

    public TrustedForwardedHeadersMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var trustedNetworks = await LoadTrustedNetworksAsync();
        if (trustedNetworks is not null)
        {
            ApplyForwardedHeaders(context, trustedNetworks);
        }

        await _next(context);
    }

    private static async Task<List<string>?> LoadTrustedNetworksAsync()
    {
        await using var dataContext = DataContext.CreateStaticInstance();
        var config = await dataContext.GeneralConfigs.AsNoTracking().FirstOrDefaultAsync();
        if (config is null || !config.Auth.TrustForwardedHeaders)
        {
            return null;
        }

        return config.Auth.TrustedNetworks;
    }

    public static void ApplyForwardedHeaders(HttpContext context, List<string> trustedNetworks)
    {
        var peer = context.Connection.RemoteIpAddress;
        if (peer is null || !IsTrustedHop(peer, trustedNetworks))
        {
            return;
        }

        StringValues forwardedFor = context.Request.Headers["X-Forwarded-For"];
        if (forwardedFor.Count == 0)
        {
            return;
        }

        // ToString joins repeated header lines with commas, and HAProxy sends its hop as a separate line
        IPAddress? resolvedRemoteIp = ResolveForwardedClient(forwardedFor.ToString(), trustedNetworks);

        // Keeping the trusted peer here would grant its trust to a client the proxy failed to name
        context.Connection.RemoteIpAddress = resolvedRemoteIp;
        if (resolvedRemoteIp is null)
        {
            return;
        }

        // X-Forwarded-Proto / X-Forwarded-Host are also comma-separated lists in multi-hop chains
        var forwardedProto = context.Request.Headers["X-Forwarded-Proto"].FirstOrDefault();
        if (!string.IsNullOrEmpty(forwardedProto))
        {
            var scheme = forwardedProto.Split(',')[0].Trim();
            if (scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
                scheme.Equals("http", StringComparison.OrdinalIgnoreCase))
            {
                context.Request.Scheme = scheme;
            }
        }

        var forwardedHost = context.Request.Headers["X-Forwarded-Host"].FirstOrDefault();
        if (!string.IsNullOrEmpty(forwardedHost))
        {
            var host = forwardedHost.Split(',')[0].Trim();
            if (!string.IsNullOrEmpty(host))
            {
                context.Request.Host = new HostString(host);
            }
        }
    }

    private static IPAddress? ResolveForwardedClient(string forwardedFor, List<string> trustedNetworks)
    {
        string[] entries = forwardedFor.Split(
            ',',
            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        IPAddress? resolved = null;
        for (int i = entries.Length - 1; i >= 0; i--)
        {
            // IPEndPoint also accepts "ip:port", which some proxies send
            if (!IPEndPoint.TryParse(entries[i], out IPEndPoint? endPoint))
            {
                return null;
            }

            resolved = endPoint.Address;
            if (!IsTrustedHop(resolved, trustedNetworks))
            {
                break;
            }
        }

        return resolved;
    }

    private static bool IsTrustedHop(IPAddress address, List<string> trustedNetworks)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.IsLocalAddress())
        {
            return true;
        }

        foreach (var cidr in trustedNetworks)
        {
            if (TrustedNetworkAuthenticationHandler.MatchesCidr(address, cidr))
            {
                return true;
            }
        }

        return false;
    }
}
