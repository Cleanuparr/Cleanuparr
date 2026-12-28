using System.Threading.Channels;
using Cleanuparr.Infrastructure.Http.DynamicHttpClientSystem;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Http;

public sealed class ResponseTimeoutStreamTests
{
    private static readonly TimeSpan ReadDeadline = TimeSpan.FromSeconds(30);

    private sealed class BlockingStream : Stream
    {
        private readonly TaskCompletionSource _readStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task ReadStarted => _readStarted.Task;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _readStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class ChannelStream : Stream
    {
        private readonly Channel<byte[]> _chunks = Channel.CreateUnbounded<byte[]>();

        public void Supply(params byte[] chunk) => _chunks.Writer.TryWrite(chunk);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            byte[] chunk = await _chunks.Reader.ReadAsync(cancellationToken);
            chunk.CopyTo(buffer);
            return chunk.Length;
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class TrackingStream : MemoryStream
    {
        public TrackingStream() : base([1, 2, 3])
        {
        }

        public bool DisposeCalled { get; private set; }

        public bool DisposeAsyncCalled { get; private set; }

        protected override void Dispose(bool disposing)
        {
            DisposeCalled = true;
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            DisposeAsyncCalled = true;
            await base.DisposeAsync();
        }
    }

    [Fact]
    public async Task ReadAsync_SilentStream_FailsAfterTimeout()
    {
        FakeTimeProvider time = new();
        using ResponseTimeoutStream stream = new(new BlockingStream(), TimeSpan.FromSeconds(5), time);

        ValueTask<int> read = stream.ReadAsync(new byte[16]);
        time.Advance(TimeSpan.FromSeconds(5));

        ResponseBodyTimeoutException exception =
            await Should.ThrowAsync<ResponseBodyTimeoutException>(() => read.AsTask().WaitAsync(ReadDeadline));
        exception.Message.ShouldBe("no data received for 5 seconds");
        exception.Timeout.ShouldBe(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ReadAsync_SteadyDataLongerThanTimeout_Succeeds()
    {
        FakeTimeProvider time = new();
        ChannelStream inner = new();
        using ResponseTimeoutStream stream = new(inner, TimeSpan.FromSeconds(5), time);
        byte[] buffer = new byte[16];
        DateTimeOffset startedAt = time.GetUtcNow();

        for (int index = 0; index < 4; index++)
        {
            ValueTask<int> read = stream.ReadAsync(buffer);
            time.Advance(TimeSpan.FromSeconds(2));
            inner.Supply((byte)(index + 1));

            int bytesRead = await read;
            bytesRead.ShouldBe(1);
            buffer[0].ShouldBe((byte)(index + 1));
        }

        (time.GetUtcNow() - startedAt).ShouldBe(TimeSpan.FromSeconds(8));
    }

    [Fact]
    public async Task ReadAsync_ConsumerPauseLongerThanTimeout_DoesNotFailNextRead()
    {
        FakeTimeProvider time = new();
        ChannelStream inner = new();
        using ResponseTimeoutStream stream = new(inner, TimeSpan.FromSeconds(5), time);
        byte[] buffer = new byte[16];

        inner.Supply(1);
        (await stream.ReadAsync(buffer)).ShouldBe(1);

        time.Advance(TimeSpan.FromSeconds(20));

        ValueTask<int> read = stream.ReadAsync(buffer);
        time.Advance(TimeSpan.FromSeconds(2));
        inner.Supply(2);

        (await read).ShouldBe(1);
        buffer[0].ShouldBe((byte)2);
    }

    [Fact]
    public async Task ReadAsync_WithCancellationByCaller_SurfacesOperationCanceledException()
    {
        FakeTimeProvider time = new();
        using CancellationTokenSource cancellation = new();
        using ResponseTimeoutStream stream = new(new BlockingStream(), TimeSpan.FromSeconds(5), time);

        ValueTask<int> read = stream.ReadAsync(new byte[16], cancellation.Token);
        cancellation.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => read.AsTask().WaitAsync(ReadDeadline));
    }

    [Fact]
    public async Task ReadAsync_AtEndOfStream_ReturnsZero()
    {
        FakeTimeProvider time = new();
        using MemoryStream inner = new([1, 2, 3]);
        using ResponseTimeoutStream stream = new(inner, TimeSpan.FromSeconds(5), time);
        byte[] buffer = new byte[8];

        (await stream.ReadAsync(buffer)).ShouldBe(3);

        time.Advance(TimeSpan.FromSeconds(20));

        (await stream.ReadAsync(buffer)).ShouldBe(0);
    }

    [Fact]
    public async Task ReadAsync_ByteArrayOverload_SilentStream_FailsAfterTimeout()
    {
        FakeTimeProvider time = new();
        using ResponseTimeoutStream stream = new(new BlockingStream(), TimeSpan.FromSeconds(5), time);
        byte[] buffer = new byte[16];

        Task<int> read = stream.ReadAsync(buffer, 0, buffer.Length, CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(5));

        await Should.ThrowAsync<ResponseBodyTimeoutException>(() => read.WaitAsync(ReadDeadline));
    }

    [Fact]
    public async Task SyncRead_SilentStream_FailsAfterTimeout()
    {
        FakeTimeProvider time = new();
        BlockingStream inner = new();
        using ResponseTimeoutStream stream = new(inner, TimeSpan.FromSeconds(5), time);
        byte[] buffer = new byte[16];

        Task<int> read = Task.Run(() => stream.Read(buffer, 0, buffer.Length));
        await inner.ReadStarted.WaitAsync(ReadDeadline);
        time.Advance(TimeSpan.FromSeconds(5));

        await Should.ThrowAsync<ResponseBodyTimeoutException>(() => read.WaitAsync(ReadDeadline));
    }

    [Fact]
    public async Task ReadAsync_SpanOverload_ReadsData()
    {
        FakeTimeProvider time = new();
        using MemoryStream inner = new([1, 2, 3]);
        using ResponseTimeoutStream stream = new(inner, TimeSpan.FromSeconds(5), time);
        byte[] buffer = new byte[8];

        int bytesRead = stream.Read(buffer.AsSpan());

        bytesRead.ShouldBe(3);
        buffer.AsSpan(0, 3).ToArray().ShouldBe([1, 2, 3]);
    }

    [Fact]
    public async Task CopyToAsync_SteadyStream_CopiesAllData()
    {
        FakeTimeProvider time = new();
        ChannelStream inner = new();
        inner.Supply(1, 2);
        inner.Supply(3);
        using ResponseTimeoutStream stream = new(inner, TimeSpan.FromSeconds(5), time);
        using MemoryStream destination = new();

        Task copy = stream.CopyToAsync(destination);
        time.Advance(TimeSpan.FromSeconds(2));
        inner.Supply([]);
        await copy;

        destination.ToArray().ShouldBe([1, 2, 3]);
    }

    [Fact]
    public async Task CopyToAsync_SilentStream_FailsAfterTimeout()
    {
        FakeTimeProvider time = new();
        BlockingStream inner = new();
        using ResponseTimeoutStream stream = new(inner, TimeSpan.FromSeconds(5), time);
        using MemoryStream destination = new();

        Task copy = stream.CopyToAsync(destination);
        await inner.ReadStarted.WaitAsync(ReadDeadline);
        time.Advance(TimeSpan.FromSeconds(5));

        await Should.ThrowAsync<ResponseBodyTimeoutException>(() => copy.WaitAsync(ReadDeadline));
    }

    [Fact]
    public void Dispose_DisposesInnerStream()
    {
        TrackingStream inner = new();
        ResponseTimeoutStream stream = new(inner, TimeSpan.FromSeconds(5), new FakeTimeProvider());

        stream.Dispose();

        inner.DisposeCalled.ShouldBeTrue();
    }

    [Fact]
    public async Task DisposeAsync_DisposesInnerStream()
    {
        TrackingStream inner = new();
        ResponseTimeoutStream stream = new(inner, TimeSpan.FromSeconds(5), new FakeTimeProvider());

        await stream.DisposeAsync();

        inner.DisposeAsyncCalled.ShouldBeTrue();
    }
}
