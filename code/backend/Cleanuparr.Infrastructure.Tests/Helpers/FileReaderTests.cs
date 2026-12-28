using System.Net;
using System.Text;
using Cleanuparr.Infrastructure.Helpers;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Helpers;

public class FileReaderTests
{
    [Theory]
    [InlineData("http://example.test/blocklist.txt")]
    [InlineData("https://cleanuparr.pages.dev/blacklist")]
    public void IsRemote_WithAnHttpUrl_ReturnsTrue(string path)
    {
        FileReader.IsRemote(path).ShouldBeTrue();
    }

    [Theory]
    [InlineData("/config/blocklist.txt")]
    [InlineData("blocklist.txt")]
    [InlineData("./blocklist.txt")]
    [InlineData(@"C:\config\blocklist.txt")]
    [InlineData("file:///config/blocklist.txt")]
    [InlineData("ftp://example.test/blocklist.txt")]
    [InlineData("")]
    [InlineData(null)]
    public void IsRemote_WithAnythingElse_ReturnsFalse(string? path)
    {
        FileReader.IsRemote(path).ShouldBeFalse();
    }

    [Fact]
    public void ToLocalPath_WithAFileUri_ReturnsThePathItPointsAt()
    {
        FileReader.ToLocalPath("file:///config/blocklist.txt").ShouldBe("/config/blocklist.txt");
    }

    [Fact]
    public void ToLocalPath_WithAnEncodedFileUri_Decodes()
    {
        FileReader.ToLocalPath("file:///config/my%20blocklist.txt").ShouldBe("/config/my blocklist.txt");
    }

    [Theory]
    [InlineData("/config/blocklist.txt")]
    [InlineData("blocklist.txt")]
    [InlineData("./blocklist.txt")]
    public void ToLocalPath_WithAPlainPath_LeavesItAlone(string path)
    {
        FileReader.ToLocalPath(path).ShouldBe(path);
    }

    [Fact]
    public async Task ReadContentAsync_WithAFileUri_ReadsTheFile()
    {
        string file = Path.Combine(Path.GetTempPath(), $"cleanuparr-filereader-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(file, "first-pattern");

        try
        {
            FileReader reader = new(Substitute.For<IHttpClientFactory>());

            string[] lines = await reader.ReadContentAsync(new Uri(file).AbsoluteUri, CancellationToken.None);

            lines.ShouldBe(["first-pattern"]);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task ReadContentAsync_CancelWhileWaitingForRemoteReply_Throws()
    {
        TaskCompletionSource requestReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeHttpMessageHandler handler = new();
        handler.SetupResponse(async (_, cancellationToken) =>
        {
            requestReceived.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("the handler should only complete by cancellation");
        });
        FileReader reader = CreateReader(handler);
        using CancellationTokenSource cts = new();

        Task<string[]> read = reader.ReadContentAsync("https://example.test/blocklist.txt", cts.Token);
        await requestReceived.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => read.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task ReadContentAsync_CancelWhileBodyArrives_Throws()
    {
        TaskCompletionSource bodyStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeHttpMessageHandler handler = new();
        handler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new SlowBodyContent(bodyStarted)
        }));
        FileReader reader = CreateReader(handler);
        using CancellationTokenSource cts = new();

        Task<string[]> read = reader.ReadContentAsync("https://example.test/blocklist.txt", cts.Token);
        await bodyStarted.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => read.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    private static FileReader CreateReader(FakeHttpMessageHandler handler)
    {
        IHttpClientFactory factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(new HttpClient(handler));
        return new FileReader(factory);
    }

    private sealed class SlowBodyContent : HttpContent
    {
        private readonly TaskCompletionSource _bodyStarted;

        public SlowBodyContent(TaskCompletionSource bodyStarted)
        {
            _bodyStarted = bodyStarted;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            return SerializeToStreamAsync(stream, context, CancellationToken.None);
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            await stream.WriteAsync(Encoding.UTF8.GetBytes("first-pattern"), cancellationToken);
            await stream.FlushAsync(cancellationToken);
            _bodyStarted.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
