using System.Text;

namespace Cleanuparr.StressTests.Mock;

/// <summary>
/// Writes a cached response body between small per-request framing pieces without copying the body.
/// </summary>
public static class MockResponseWriter
{
    public static async Task WriteJsonAsync(HttpContext ctx, string prefix, byte[] body, string suffix)
    {
        ctx.Response.ContentType = "application/json";
        await ctx.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(prefix), ctx.RequestAborted);
        await ctx.Response.Body.WriteAsync(body, ctx.RequestAborted);
        await ctx.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(suffix), ctx.RequestAborted);
    }

    public static async Task WriteBytesAsync(HttpContext ctx, string contentType, byte[] body)
    {
        ctx.Response.ContentType = contentType;
        await ctx.Response.Body.WriteAsync(body, ctx.RequestAborted);
    }
}
