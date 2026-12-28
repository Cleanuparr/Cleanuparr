namespace Cleanuparr.Infrastructure.Http.DynamicHttpClientSystem;

/// <summary>
/// Limits how long a response body read can wait for data.
/// </summary>
public sealed class ResponseTimeoutMessageHandler : DelegatingHandler
{
    private readonly Func<TimeSpan> _timeout;

    public ResponseTimeoutMessageHandler(Func<TimeSpan> timeout)
    {
        ArgumentNullException.ThrowIfNull(timeout);

        _timeout = timeout;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.Content = new ResponseTimeoutContent(response.Content, _timeout());
        return response;
    }
}
