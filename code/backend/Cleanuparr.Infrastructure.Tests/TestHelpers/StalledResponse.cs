using System.Net;
using Cleanuparr.Infrastructure.Http.DynamicHttpClientSystem;
using Microsoft.Extensions.Time.Testing;

namespace Cleanuparr.Infrastructure.Tests.TestHelpers;

/// <summary>
/// Builds an HTTP response whose body stalls until fake time passes the silence timeout.
/// </summary>
public sealed class StalledResponse
{
    private readonly FakeTimeProvider _timeProvider = new();
    private readonly StallingStream _stream = new();
    private readonly TimeSpan _timeout;

    public StalledResponse(TimeSpan timeout)
    {
        _timeout = timeout;
    }

    public HttpResponseMessage CreateResponse(HttpStatusCode statusCode = HttpStatusCode.OK) =>
        new(statusCode)
        {
            Content = new ResponseTimeoutContent(new StreamContent(_stream), _timeout, _timeProvider),
        };

    /// <summary>
    /// Waits for the body read to start, then advances fake time past the timeout.
    /// </summary>
    public async Task TimeoutAsync()
    {
        await _stream.ReadStarted.WaitAsync(TimeSpan.FromSeconds(30));
        _timeProvider.Advance(_timeout);
    }
}
