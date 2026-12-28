using System.Net;

namespace Cleanuparr.Infrastructure.Http.DynamicHttpClientSystem;

/// <summary>
/// Wraps response content so body reads fail after the configured silence timeout.
/// </summary>
internal sealed class ResponseTimeoutContent : HttpContent
{
    private readonly HttpContent _inner;
    private readonly TimeSpan _timeout;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Wraps response content with a silence timeout.
    /// </summary>
    /// <param name="inner">The content carrying the response body.</param>
    /// <param name="timeout">How long a body read may wait for data.</param>
    /// <param name="timeProvider">Clock that measures silence, or system time when null.</param>
    public ResponseTimeoutContent(HttpContent inner, TimeSpan timeout, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(inner);

        _inner = inner;
        _timeout = timeout;
        _timeProvider = timeProvider ?? TimeProvider.System;

        foreach (KeyValuePair<string, IEnumerable<string>> header in inner.Headers)
        {
            Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
    }

    protected override Task<Stream> CreateContentReadStreamAsync() =>
        CreateContentReadStreamAsync(CancellationToken.None);

    protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
    {
        Stream innerStream = await _inner.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return new ResponseTimeoutStream(innerStream, _timeout, _timeProvider);
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        await using Stream source = await CreateContentReadStreamAsync(cancellationToken).ConfigureAwait(false);
        await source.CopyToAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    protected override bool TryComputeLength(out long length)
    {
        if (_inner.Headers.ContentLength.HasValue)
        {
            length = _inner.Headers.ContentLength.Value;
            return true;
        }

        length = 0;
        return false;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.Dispose();
        }

        base.Dispose(disposing);
    }
}
