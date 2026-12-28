namespace Cleanuparr.Infrastructure.Http.DynamicHttpClientSystem;

/// <summary>
/// Limits how long a response body read can wait for data.
/// </summary>
public sealed class ResponseTimeoutMessageHandler : DelegatingHandler
{
    private readonly TimeSpan _timeout;
    private readonly TimeProvider _timeProvider;

    public ResponseTimeoutMessageHandler(TimeSpan timeout)
        : this(timeout, TimeProvider.System)
    {
    }

    internal ResponseTimeoutMessageHandler(TimeSpan timeout, TimeProvider timeProvider)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);

        _timeout = timeout;
        _timeProvider = timeProvider;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.Content = new ResponseTimeoutContent(response.Content, _timeout, _timeProvider);
        return response;
    }
}
