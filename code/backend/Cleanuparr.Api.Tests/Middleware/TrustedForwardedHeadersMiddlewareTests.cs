using System.Net;
using Cleanuparr.Api.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Shouldly;

namespace Cleanuparr.Api.Tests.Middleware;

public class TrustedForwardedHeadersMiddlewareTests
{
    private static HttpContext NewContext(IPAddress peer, Action<HttpContext>? configure = null)
    {
        var ctx = new DefaultHttpContext();
        ctx.Connection.RemoteIpAddress = peer;
        ctx.Request.Scheme = "http";
        ctx.Request.Host = new HostString("backend.local");
        configure?.Invoke(ctx);
        return ctx;
    }

    [Fact]
    public void Untrusted_direct_peer_leaves_everything_alone()
    {
        var ctx = NewContext(IPAddress.Parse("203.0.113.1"), c =>
        {
            c.Request.Headers["X-Forwarded-For"] = "10.0.0.5";
            c.Request.Headers["X-Forwarded-Proto"] = "https";
            c.Request.Headers["X-Forwarded-Host"] = "spoofed.example.com";
        });

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string>());

        ctx.Connection.RemoteIpAddress.ShouldBe(IPAddress.Parse("203.0.113.1"));
        ctx.Request.Scheme.ShouldBe("http");
        ctx.Request.Host.Value.ShouldBe("backend.local");
    }

    [Fact]
    public void Local_peer_no_xff_is_a_no_op()
    {
        var ctx = NewContext(IPAddress.Loopback);

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string>());

        ctx.Connection.RemoteIpAddress.ShouldBe(IPAddress.Loopback);
    }

    [Fact]
    public void Spoofed_local_xff_with_appended_attacker_promotes_attacker_ip_only()
    {
        var ctx = NewContext(IPAddress.Loopback, c =>
            c.Request.Headers["X-Forwarded-For"] = "10.0.0.5, 99.99.99.99");

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string>());

        ctx.Connection.RemoteIpAddress.ShouldBe(IPAddress.Parse("99.99.99.99"));
    }

    [Fact]
    public void Single_xff_entry_from_overwrite_mode_proxy_becomes_client_ip()
    {
        var ctx = NewContext(IPAddress.Loopback, c => c.Request.Headers["X-Forwarded-For"] = "203.0.113.45");

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string>());

        ctx.Connection.RemoteIpAddress.ShouldBe(IPAddress.Parse("203.0.113.45"));
    }

    [Fact]
    public void Legitimate_lan_client_through_local_proxy_resolves_to_lan_ip()
    {
        var ctx = NewContext(IPAddress.Loopback, c => c.Request.Headers["X-Forwarded-For"] = "192.168.1.50");

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string>());

        ctx.Connection.RemoteIpAddress.ShouldBe(IPAddress.Parse("192.168.1.50"));
    }

    [Fact]
    public void Custom_trusted_network_pops_through_to_real_client()
    {
        var ctx = NewContext(IPAddress.Loopback, c => c.Request.Headers["X-Forwarded-For"] = "100.64.1.5, 100.64.0.7");

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string> { "100.64.0.0/10" });

        ctx.Connection.RemoteIpAddress.ShouldBe(IPAddress.Parse("100.64.1.5"));
    }

    [Fact]
    public void Forwarded_proto_and_host_applied_when_chain_consumed()
    {
        var ctx = NewContext(IPAddress.Loopback, c =>
        {
            c.Request.Headers["X-Forwarded-For"] = "203.0.113.45";
            c.Request.Headers["X-Forwarded-Proto"] = "https";
            c.Request.Headers["X-Forwarded-Host"] = "cleanuparr.example.com";
        });

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string>());

        ctx.Request.Scheme.ShouldBe("https");
        ctx.Request.Host.Value.ShouldBe("cleanuparr.example.com");
    }

    [Fact]
    public void Forwarded_proto_not_applied_when_peer_untrusted()
    {
        var ctx = NewContext(IPAddress.Parse("203.0.113.1"), c => c.Request.Headers["X-Forwarded-Proto"] = "https");

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string>());

        ctx.Request.Scheme.ShouldBe("http");
    }

    [Fact]
    public void X_real_ip_is_ignored()
    {
        var ctx = NewContext(IPAddress.Loopback, c => c.Request.Headers["X-Real-IP"] = "10.0.0.5");

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string>());

        ctx.Connection.RemoteIpAddress.ShouldBe(IPAddress.Loopback);
    }

    [Fact]
    public void Malformed_xff_entry_fails_closed()
    {
        var ctx = NewContext(IPAddress.Loopback, c =>
        {
            c.Request.Headers["X-Forwarded-For"] = "10.0.0.5, not-an-ip";
            c.Request.Headers["X-Forwarded-Proto"] = "https";
        });

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string>());

        ctx.Connection.RemoteIpAddress.ShouldBeNull();
        ctx.Request.Scheme.ShouldBe("http");
    }

    [Fact]
    public void Empty_entries_in_xff_are_skipped()
    {
        // nginx with `proxy_set_header X-Forwarded-For "$http_x_forwarded_for, 1.2.3.4"`
        // produces a leading empty entry when the input header was absent.
        var ctx = NewContext(IPAddress.Loopback, c => c.Request.Headers["X-Forwarded-For"] = ", 99.99.99.99");

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string>());

        ctx.Connection.RemoteIpAddress.ShouldBe(IPAddress.Parse("99.99.99.99"));
    }

    [Fact]
    public void Ipv4_mapped_ipv6_loopback_is_treated_as_trusted()
    {
        // Kestrel may surface "::ffff:127.0.0.1" as the peer.
        var mapped = IPAddress.Parse("::ffff:127.0.0.1");
        var ctx = NewContext(mapped, c => c.Request.Headers["X-Forwarded-For"] = "203.0.113.45");

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string>());

        ctx.Connection.RemoteIpAddress.ShouldBe(IPAddress.Parse("203.0.113.45"));
    }

    [Fact]
    public void Forwarded_proto_comes_from_the_hop_that_named_the_client()
    {
        // CDN terminates https, then a local nginx appends its own view of the scheme
        HttpContext ctx = NewContext(IPAddress.Loopback, c =>
        {
            c.Request.Headers["X-Forwarded-For"] = "203.0.113.45, 100.64.0.7";
            c.Request.Headers["X-Forwarded-Proto"] = "https, http";
        });

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string> { "100.64.0.0/10" });

        ctx.Connection.RemoteIpAddress.ShouldBe(IPAddress.Parse("203.0.113.45"));
        ctx.Request.Scheme.ShouldBe("https");
    }

    [Fact]
    public void Forwarded_proto_stops_at_the_first_untrusted_hop()
    {
        HttpContext ctx = NewContext(IPAddress.Loopback, c =>
        {
            c.Request.Headers["X-Forwarded-For"] = "203.0.113.45, 100.64.0.7";
            c.Request.Headers["X-Forwarded-Proto"] = "https, http";
        });

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string>());

        ctx.Connection.RemoteIpAddress.ShouldBe(IPAddress.Parse("100.64.0.7"));
        ctx.Request.Scheme.ShouldBe("http");
    }

    [Fact]
    public void Overwritten_forwarded_proto_applies_to_a_deeper_client()
    {
        HttpContext ctx = NewContext(IPAddress.Loopback, c =>
        {
            c.Request.Headers["X-Forwarded-For"] = "203.0.113.45, 100.64.0.7";
            c.Request.Headers["X-Forwarded-Proto"] = "https";
        });

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string> { "100.64.0.0/10" });

        ctx.Request.Scheme.ShouldBe("https");
    }

    [Fact]
    public void Forwarded_proto_with_unknown_scheme_is_ignored()
    {
        // Anything outside the http/https allowlist is dropped to keep
        // arbitrary values (e.g. "javascript:") from flowing into URLs.
        var ctx = NewContext(IPAddress.Loopback, c =>
        {
            c.Request.Headers["X-Forwarded-For"] = "203.0.113.45";
            c.Request.Headers["X-Forwarded-Proto"] = "javascript:";
        });

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string>());

        ctx.Request.Scheme.ShouldBe("http");
    }

    [Fact]
    public void Client_supplied_forwarded_host_is_ignored_behind_an_appending_proxy()
    {
        HttpContext ctx = NewContext(IPAddress.Loopback, c =>
        {
            c.Request.Headers["X-Forwarded-For"] = "203.0.113.45";
            c.Request.Headers["X-Forwarded-Host"] = "attacker.example.com, cleanuparr.example.com";
        });

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string>());

        ctx.Request.Host.Value.ShouldBe("cleanuparr.example.com");
    }

    [Fact]
    public void Client_supplied_forwarded_host_line_is_ignored_behind_a_line_adding_proxy()
    {
        HttpContext ctx = NewContext(IPAddress.Loopback, c =>
        {
            c.Request.Headers["X-Forwarded-For"] = "203.0.113.45";
            c.Request.Headers["X-Forwarded-Host"] = new StringValues(new[] { "attacker.example.com", "cleanuparr.example.com" });
            c.Request.Headers["X-Forwarded-Proto"] = new StringValues(new[] { "http", "https" });
        });

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string>());

        ctx.Request.Host.Value.ShouldBe("cleanuparr.example.com");
        ctx.Request.Scheme.ShouldBe("https");
    }

    [Fact]
    public void Malformed_entry_mid_chain_clears_remote_ip()
    {
        HttpContext ctx = NewContext(IPAddress.Loopback, c =>
            c.Request.Headers["X-Forwarded-For"] = "not-an-ip, 10.0.0.5");

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string>());

        ctx.Connection.RemoteIpAddress.ShouldBeNull();
    }

    [Fact]
    public void Multiple_xff_header_lines_are_read_as_one_chain()
    {
        // HAProxy adds its own XFF line instead of appending to the client's
        HttpContext ctx = NewContext(IPAddress.Loopback, c =>
            c.Request.Headers["X-Forwarded-For"] = new StringValues(new[] { "127.0.0.1", "198.51.100.42" }));

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string>());

        ctx.Connection.RemoteIpAddress.ShouldBe(IPAddress.Parse("198.51.100.42"));
    }

    [Fact]
    public void Multiple_xff_header_lines_keep_their_order()
    {
        HttpContext ctx = NewContext(IPAddress.Loopback, c =>
            c.Request.Headers["X-Forwarded-For"] = new StringValues(new[] { "198.51.100.42", "10.0.0.5" }));

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string>());

        ctx.Connection.RemoteIpAddress.ShouldBe(IPAddress.Parse("198.51.100.42"));
    }

    [Theory]
    [InlineData("198.51.100.42:54321", "198.51.100.42")]
    [InlineData("[2001:db8::1]:443", "2001:db8::1")]
    [InlineData("2001:db8::1", "2001:db8::1")]
    [InlineData("127.0.0.1:1234", "127.0.0.1")]
    public void Xff_entry_with_port_resolves_to_its_address(string forwardedFor, string expected)
    {
        HttpContext ctx = NewContext(IPAddress.Loopback, c => c.Request.Headers["X-Forwarded-For"] = forwardedFor);

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string>());

        ctx.Connection.RemoteIpAddress.ShouldBe(IPAddress.Parse(expected));
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData(", ")]
    [InlineData("   ")]
    public void Unresolvable_xff_clears_remote_ip(string forwardedFor)
    {
        HttpContext ctx = NewContext(IPAddress.Loopback, c =>
        {
            c.Request.Headers["X-Forwarded-For"] = forwardedFor;
            c.Request.Headers["X-Forwarded-Proto"] = "https";
        });

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string>());

        ctx.Connection.RemoteIpAddress.ShouldBeNull();
        ctx.Request.Scheme.ShouldBe("http");
    }

    [Fact]
    public void Junk_left_of_first_untrusted_entry_is_ignored()
    {
        HttpContext ctx = NewContext(IPAddress.Loopback, c =>
            c.Request.Headers["X-Forwarded-For"] = "unknown, 198.51.100.42");

        TrustedForwardedHeadersMiddleware.ApplyForwardedHeaders(ctx, new List<string>());

        ctx.Connection.RemoteIpAddress.ShouldBe(IPAddress.Parse("198.51.100.42"));
    }
}
