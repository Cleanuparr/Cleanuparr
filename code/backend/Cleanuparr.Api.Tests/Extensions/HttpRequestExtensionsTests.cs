using Cleanuparr.Api.Extensions;
using Microsoft.AspNetCore.Http;
using Shouldly;

namespace Cleanuparr.Api.Tests.Extensions;

public class HttpRequestExtensionsTests
{
    private const string Host = "cleanuparr.lan:11011";

    [Theory]
    [InlineData(null, null, null, null)]
    [InlineData("same-origin", null, null, null)]
    [InlineData("same-origin", "http://proxy-name.example", null, null)]
    [InlineData("none", null, null, null)]
    [InlineData("cross-site", null, null, "unknown")]
    [InlineData("cross-site", "https://other-site.example", null, "other-site.example")]
    [InlineData("same-site", null, null, "unknown")]
    [InlineData("same-site", "http://other.lan", null, "other.lan")]
    [InlineData("same-site", "http://cleanuparr.lan:8989", null, "cleanuparr.lan")]
    [InlineData(null, "http://cleanuparr.lan:11011", null, null)]
    [InlineData(null, "http://CLEANUPARR.lan:11011", null, null)]
    [InlineData(null, "http://cleanuparr.lan:8989", null, "cleanuparr.lan")]
    [InlineData(null, "http://cleanuparr.lan", null, "cleanuparr.lan")]
    [InlineData(null, "https://other-site.example", null, "other-site.example")]
    [InlineData(null, "https://cleanuparr.lan.other-site.example", null, "cleanuparr.lan.other-site.example")]
    [InlineData(null, "https://other-site.example", "http://cleanuparr.lan:11011/", "other-site.example")]
    [InlineData(null, "null", null, "unknown")]
    [InlineData(null, null, "http://cleanuparr.lan:11011/settings", null)]
    [InlineData(null, null, "https://other-site.example/page?token=secret", "other-site.example")]
    public void GetOtherSite_ReadsTheBrowserHeaders(string? fetchSite, string? origin, string? referer, string? expected)
    {
        HttpRequest request = CreateRequest(Host, fetchSite, origin, referer);

        request.GetOtherSite(allowDevServer: false).ShouldBe(expected);
    }

    [Theory]
    [InlineData("https://cleanuparr.lan")]
    [InlineData("http://cleanuparr.lan:8080")]
    public void GetOtherSite_IgnoresThePortWhenAProxyDropsIt(string origin)
    {
        HttpRequest request = CreateRequest("cleanuparr.lan", null, origin, null);

        request.GetOtherSite(allowDevServer: false).ShouldBeNull();
    }

    [Theory]
    [InlineData("cleanuparr.example", null)]
    [InlineData("cleanuparr.example:80, inner.proxy", null)]
    [InlineData("cleanuparr.example:8443", "cleanuparr.example")]
    [InlineData("other.example", "cleanuparr.example")]
    public void GetOtherSite_AcceptsTheForwardedHost(string forwardedHost, string? expected)
    {
        HttpRequest request = CreateRequest("backend:11011", null, "http://cleanuparr.example", null);
        request.Headers["X-Forwarded-Host"] = forwardedHost;

        request.GetOtherSite(allowDevServer: false).ShouldBe(expected);
    }

    [Fact]
    public void GetOtherSite_ComparesIpv6Hosts()
    {
        HttpRequest request = CreateRequest("[fd00::1]:11011", null, "http://[fd00::1]:11011", null);

        request.GetOtherSite(allowDevServer: false).ShouldBeNull();
    }

    private static HttpRequest CreateRequest(string host, string? fetchSite, string? origin, string? referer)
    {
        HttpRequest request = new DefaultHttpContext().Request;
        request.Host = new HostString(host);
        AddHeader(request, "Sec-Fetch-Site", fetchSite);
        AddHeader(request, "Origin", origin);
        AddHeader(request, "Referer", referer);
        return request;
    }

    private static void AddHeader(HttpRequest request, string name, string? value)
    {
        if (value is not null)
        {
            request.Headers[name] = value;
        }
    }
}
