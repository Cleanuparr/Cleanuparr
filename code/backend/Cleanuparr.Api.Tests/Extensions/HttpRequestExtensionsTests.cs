using Cleanuparr.Api.Extensions;
using Microsoft.AspNetCore.Http;
using Shouldly;

namespace Cleanuparr.Api.Tests.Extensions;

public class HttpRequestExtensionsTests
{
    private const string Host = "cleanuparr.lan:11011";

    [Theory]
    [InlineData(null, null, null, false)]
    [InlineData("same-origin", null, null, false)]
    [InlineData("same-origin", "http://proxy-name.example", null, false)]
    [InlineData("none", null, null, false)]
    [InlineData("cross-site", null, null, true)]
    [InlineData("cross-site", "http://cleanuparr.lan:11011", null, true)]
    [InlineData("same-site", "http://cleanuparr.lan:4200", null, false)]
    [InlineData("same-site", "http://other.lan", null, true)]
    [InlineData(null, "http://cleanuparr.lan:11011", null, false)]
    [InlineData(null, "https://CLEANUPARR.lan", null, false)]
    [InlineData(null, "https://other-site.example", null, true)]
    [InlineData(null, "https://cleanuparr.lan.other-site.example", null, true)]
    [InlineData(null, "https://other-site.example", "http://cleanuparr.lan:11011/", true)]
    [InlineData(null, "null", null, true)]
    [InlineData(null, null, "http://cleanuparr.lan:11011/settings", false)]
    [InlineData(null, null, "https://other-site.example/page", true)]
    public void IsFromOtherSite_ReadsTheBrowserHeaders(string? fetchSite, string? origin, string? referer, bool expected)
    {
        HttpRequest request = CreateRequest(Host, fetchSite, origin, referer);

        request.IsFromOtherSite().ShouldBe(expected);
    }

    [Theory]
    [InlineData("cleanuparr.example", false)]
    [InlineData("cleanuparr.example:8443, inner.proxy", false)]
    [InlineData("other.example", true)]
    public void IsFromOtherSite_AcceptsTheForwardedHost(string forwardedHost, bool expected)
    {
        HttpRequest request = CreateRequest("backend:11011", null, "http://cleanuparr.example", null);
        request.Headers["X-Forwarded-Host"] = forwardedHost;

        request.IsFromOtherSite().ShouldBe(expected);
    }

    [Fact]
    public void IsFromOtherSite_ComparesIpv6Hosts()
    {
        HttpRequest request = CreateRequest("[fd00::1]:11011", null, "http://[fd00::1]:11011", null);

        request.IsFromOtherSite().ShouldBeFalse();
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
