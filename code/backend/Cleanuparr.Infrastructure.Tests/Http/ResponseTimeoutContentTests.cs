using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Cleanuparr.Infrastructure.Http.DynamicHttpClientSystem;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Http;

public sealed class ResponseTimeoutContentTests
{
    private static readonly TimeSpan ReadDeadline = TimeSpan.FromSeconds(30);

    private sealed class UnknownLengthContent : HttpContent
    {
        private readonly Stream _stream;

        public UnknownLengthContent(Stream stream)
        {
            _stream = stream;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            Task.CompletedTask;

        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) =>
            Task.FromResult(_stream);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class BlockingStream : Stream
    {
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

    [Fact]
    public async Task ReadAsStringAsync_KeepsHeadersAndBuffering()
    {
        FakeTimeProvider time = new();
        ByteArrayContent inner = new(Encoding.UTF8.GetBytes("abc"));
        inner.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        inner.Headers.ContentLength = 3;
        using ResponseTimeoutContent content = new(inner, TimeSpan.FromSeconds(5), time);

        content.Headers.ContentLength.ShouldBe(3);
        content.Headers.ContentType!.MediaType.ShouldBe("application/json");
        (await content.ReadAsStringAsync()).ShouldBe("abc");
        (await content.ReadAsStringAsync()).ShouldBe("abc");
    }

    [Fact]
    public async Task ReadAsStringAsync_ReplyWithoutLength_ReadsTheWholeBody()
    {
        MemoryStream body = new(Encoding.UTF8.GetBytes("abc"));
        using ResponseTimeoutContent content = new(new UnknownLengthContent(body), TimeSpan.FromSeconds(5), new FakeTimeProvider());

        content.Headers.ContentLength.ShouldBeNull();
        (await content.ReadAsStringAsync()).ShouldBe("abc");
    }

    [Fact]
    public async Task ReadAsStringAsync_BodyWithoutLengthHeader_ReportsTheKnownLength()
    {
        ByteArrayContent inner = new(Encoding.UTF8.GetBytes("abc"));
        using ResponseTimeoutContent content = new(inner, TimeSpan.FromSeconds(5), new FakeTimeProvider());

        content.Headers.ContentLength.ShouldBe(3);
        (await content.ReadAsStringAsync()).ShouldBe("abc");
    }

    [Fact]
    public async Task ReadAsStreamAsync_SilentContent_FailsAfterTimeout()
    {
        FakeTimeProvider time = new();
        using ResponseTimeoutContent content = new(new UnknownLengthContent(new BlockingStream()), TimeSpan.FromSeconds(5), time);

        await using Stream stream = await content.ReadAsStreamAsync();
        ValueTask<int> read = stream.ReadAsync(new byte[16]);
        time.Advance(TimeSpan.FromSeconds(5));

        ResponseBodyTimeoutException exception =
            await Should.ThrowAsync<ResponseBodyTimeoutException>(() => read.AsTask().WaitAsync(ReadDeadline));
        exception.Message.ShouldBe("no data received for 5 seconds");
    }
}
