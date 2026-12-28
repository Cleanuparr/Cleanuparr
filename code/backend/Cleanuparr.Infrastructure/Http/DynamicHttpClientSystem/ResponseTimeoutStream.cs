using System.Buffers;

namespace Cleanuparr.Infrastructure.Http.DynamicHttpClientSystem;

/// <summary>
/// Fails a read when the inner stream sends nothing for longer than the timeout.
/// The timer only runs while a read is pending, so time between reads is not counted.
/// </summary>
internal sealed class ResponseTimeoutStream : Stream
{
    private readonly Stream _inner;
    private readonly TimeSpan _timeout;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _stateLock = new();
    private readonly ITimer _timer;

    private CancellationTokenSource _timeoutCts = new();
    private bool _timerArmed;
    private bool _timedOut;
    private bool _disposed;

    public ResponseTimeoutStream(Stream inner, TimeSpan timeout, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);

        _inner = inner;
        _timeout = timeout;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _timer = _timeProvider.CreateTimer(
            static state => ((ResponseTimeoutStream)state!).OnTimeout(),
            this,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan);
    }

    public override bool CanRead => _inner.CanRead;

    public override bool CanSeek => _inner.CanSeek;

    public override bool CanWrite => _inner.CanWrite;

    public override bool CanTimeout => _inner.CanTimeout;

    public override long Length => _inner.Length;

    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    public override int ReadTimeout
    {
        get => _inner.ReadTimeout;
        set => _inner.ReadTimeout = value;
    }

    public override int WriteTimeout
    {
        get => _inner.WriteTimeout;
        set => _inner.WriteTimeout = value;
    }

    public override void Flush() => _inner.Flush();

    public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

    public override void SetLength(long value) => _inner.SetLength(value);

    public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);

    public override void Write(ReadOnlySpan<byte> buffer) => _inner.Write(buffer);

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        _inner.WriteAsync(buffer, offset, count, cancellationToken);

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
        _inner.WriteAsync(buffer, cancellationToken);

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(new Memory<byte>(buffer, offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public override int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty)
        {
            return 0;
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(buffer.Length);

        try
        {
            int read = ReadAsync(rented.AsMemory(0, buffer.Length), CancellationToken.None).AsTask().GetAwaiter().GetResult();
            rented.AsSpan(0, read).CopyTo(buffer);
            return read;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(new Memory<byte>(buffer, offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        CancellationToken timeoutToken = BeginRead();

        try
        {
            using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutToken);
            int bytesRead = await _inner.ReadAsync(buffer, linkedCts.Token).ConfigureAwait(false);
            CompleteRead();
            return bytesRead;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && IsTimedOut)
        {
            throw new ResponseBodyTimeoutException(_timeout);
        }
        finally
        {
            StopTimer();
        }
    }

    public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferSize);

        byte[] buffer = ArrayPool<byte>.Shared.Rent(bufferSize);

        try
        {
            while (true)
            {
                int bytesRead = await ReadAsync(buffer.AsMemory(0, bufferSize), cancellationToken).ConfigureAwait(false);

                if (bytesRead == 0)
                {
                    return;
                }

                await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    protected override void Dispose(bool disposing)
    {
        bool disposeInner = false;

        if (disposing)
        {
            lock (_stateLock)
            {
                if (!_disposed)
                {
                    _disposed = true;
                    _timer.Dispose();
                    _timeoutCts.Dispose();
                    disposeInner = true;
                }
            }
        }

        if (disposeInner)
        {
            _inner.Dispose();
        }

        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        bool disposeInner = false;

        lock (_stateLock)
        {
            if (!_disposed)
            {
                _disposed = true;
                _timer.Dispose();
                _timeoutCts.Dispose();
                disposeInner = true;
            }
        }

        if (disposeInner)
        {
            await _inner.DisposeAsync().ConfigureAwait(false);
        }

        GC.SuppressFinalize(this);
    }

    private CancellationToken BeginRead()
    {
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_timedOut)
            {
                throw new ResponseBodyTimeoutException(_timeout);
            }

            _timerArmed = true;
            _timer.Change(_timeout, Timeout.InfiniteTimeSpan);
            return _timeoutCts.Token;
        }
    }

    private void CompleteRead()
    {
        lock (_stateLock)
        {
            _timerArmed = false;
            _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

            if (_timedOut)
            {
                // Data arrived before the timer cancellation surfaced; keep the stream usable.
                _timedOut = false;
                _timeoutCts.Dispose();
                _timeoutCts = new CancellationTokenSource();
            }
        }
    }

    private void StopTimer()
    {
        lock (_stateLock)
        {
            if (!_timerArmed)
            {
                return;
            }

            _timerArmed = false;
            _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    private bool IsTimedOut
    {
        get
        {
            lock (_stateLock)
            {
                return _timedOut;
            }
        }
    }

    private void OnTimeout()
    {
        CancellationTokenSource? timedOutCts = null;

        lock (_stateLock)
        {
            if (_disposed || _timedOut || !_timerArmed)
            {
                return;
            }

            _timedOut = true;
            _timerArmed = false;
            timedOutCts = _timeoutCts;
        }

        // Cancel outside the lock: its callbacks can resume the pending read on this thread.
        try
        {
            timedOutCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The read finished and replaced the source before the callback ran.
        }
    }
}
