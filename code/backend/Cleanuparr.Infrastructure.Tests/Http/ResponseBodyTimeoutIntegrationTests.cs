using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Cleanuparr.Domain.Entities.Arr;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Arr;
using Cleanuparr.Infrastructure.Features.ItemStriker;
using Cleanuparr.Infrastructure.Http.DynamicHttpClientSystem;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Infrastructure.Services;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Cleanuparr.Persistence.Models.Configuration.General;
using Cleanuparr.Shared.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Http;

/// <summary>
/// Drives the real HTTP pipeline against a server that sends headers and half a body, then stalls.
/// </summary>
public sealed class ResponseBodyTimeoutIntegrationTests
{
    private const string QueuePartialBody = "{\"page\":1,\"pageSize\":200,\"totalRecords\":1,\"records\":[{\"id\":1,";
    private const string SeriesPartialBody =
        "[{\"id\":1,\"title\":\"Half\",\"qualityProfileId\":1,\"monitored\":true,\"tags\":[],\"status\":\"continuing\",\"seriesType\":\"standard\"},{\"id\":2,\"tit";
    private const int TimeoutSeconds = 5;
    private static readonly TimeSpan ReadDeadline = TimeSpan.FromSeconds(30);

    private sealed class StallingServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;
        private int _requestCount;

        public StallingServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = AcceptLoopAsync();
        }

        public int Port { get; }

        public int RequestCount => Volatile.Read(ref _requestCount);

        public Uri BaseUri => new($"http://127.0.0.1:{Port}/");

        private async Task AcceptLoopAsync()
        {
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    TcpClient client = await _listener.AcceptTcpClientAsync(_cts.Token);
                    _ = HandleAsync(client);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    NetworkStream stream = client.GetStream();
                    string path = await ReadRequestPathAsync(stream, _cts.Token);
                    Interlocked.Increment(ref _requestCount);

                    string body = path.StartsWith("/api/v3/series", StringComparison.OrdinalIgnoreCase)
                        ? SeriesPartialBody
                        : QueuePartialBody;
                    byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
                    string headers =
                        "HTTP/1.1 200 OK\r\n" +
                        "Content-Type: application/json\r\n" +
                        $"Content-Length: {bodyBytes.Length + 1000}\r\n" +
                        "Connection: close\r\n\r\n";

                    await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), _cts.Token);
                    await stream.WriteAsync(bodyBytes, _cts.Token);
                    await stream.FlushAsync(_cts.Token);
                    await Task.Delay(Timeout.InfiniteTimeSpan, _cts.Token);
                }
                catch (OperationCanceledException)
                {
                }
                catch (IOException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        private static async Task<string> ReadRequestPathAsync(NetworkStream stream, CancellationToken cancellationToken)
        {
            List<byte> received = [];
            byte[] buffer = new byte[1024];

            while (true)
            {
                int read = await stream.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                {
                    throw new IOException("connection closed before headers");
                }

                for (int index = 0; index < read; index++)
                {
                    received.Add(buffer[index]);
                }

                for (int index = 3; index < received.Count; index++)
                {
                    if (received[index - 3] == '\r'
                        && received[index - 2] == '\n'
                        && received[index - 1] == '\r'
                        && received[index] == '\n')
                    {
                        string headers = Encoding.ASCII.GetString(received.ToArray(), 0, index + 1);
                        string requestLine = headers.Split("\r\n", 2)[0];
                        string[] parts = requestLine.Split(' ');
                        return parts.Length > 1 ? parts[1] : "/";
                    }
                }

                if (received.Count > 16384)
                {
                    throw new IOException("headers too large");
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();

            try
            {
                _listener.Stop();
            }
            catch (ObjectDisposedException)
            {
            }

            try
            {
                await _acceptLoop;
            }
            catch (OperationCanceledException)
            {
            }

            _cts.Dispose();
        }
    }

    private static ServiceProvider BuildProvider()
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton<CertificateValidationService>();
        services.AddDynamicHttpClients();
        return services.BuildServiceProvider();
    }

    private static void RegisterRetryClient(IDynamicHttpClientFactory factory, int timeout)
    {
        factory.RegisterRetryClient(
            Constants.HttpClientWithRetryName,
            timeout,
            new RetryConfig { MaxRetries = 1, ExcludeUnauthorized = true },
            CertificateValidationType.Enabled,
            sendUserAgent: false);
    }

    private static HttpClient CreateRetryClient(IServiceProvider provider)
    {
        HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(Constants.HttpClientWithRetryName);
        // A busy machine can need longer than the silence timeout to answer with headers
        client.Timeout = ReadDeadline;
        return client;
    }

    private static SonarrClient CreateSonarrClient(IServiceProvider provider)
    {
        IHttpClientFactory httpClientFactory = Substitute.For<IHttpClientFactory>();
        httpClientFactory.CreateClient(Constants.HttpClientWithRetryName).Returns(_ => CreateRetryClient(provider));

        return new SonarrClient(
            NullLogger<SonarrClient>.Instance,
            httpClientFactory,
            Substitute.For<IStriker>(),
            Substitute.For<IDryRunInterceptor>());
    }

    private static ArrInstance CreateInstance(Uri baseUri) => new()
    {
        Name = "stalled-sonarr",
        Url = baseUri,
        ApiKey = "test-key",
        Version = 4,
        Enabled = true,
    };

    private static async Task ReadUntilTimeoutAsync(Stream stream)
    {
        byte[] buffer = new byte[1024];

        while (true)
        {
            int bytesRead = await stream.ReadAsync(buffer);
            if (bytesRead == 0)
            {
                throw new InvalidOperationException("unexpected end of stream");
            }
        }
    }

    [Fact]
    public async Task FactoryClient_WhenBodyStalls_FailsAfterTimeout()
    {
        await using StallingServer server = new();
        using ServiceProvider provider = BuildProvider();
        IDynamicHttpClientFactory factory = provider.GetRequiredService<IDynamicHttpClientFactory>();
        RegisterRetryClient(factory, timeout: TimeoutSeconds);

        using HttpClient client = CreateRetryClient(provider);
        using HttpResponseMessage response = await client.GetAsync(server.BaseUri, HttpCompletionOption.ResponseHeadersRead).WaitAsync(ReadDeadline);
        await using Stream stream = await response.Content.ReadAsStreamAsync().WaitAsync(ReadDeadline);

        ResponseBodyTimeoutException exception =
            await Should.ThrowAsync<ResponseBodyTimeoutException>(() => ReadUntilTimeoutAsync(stream).WaitAsync(ReadDeadline));

        exception.Message.ShouldBe($"no data received for {TimeoutSeconds} seconds");
        server.RequestCount.ShouldBe(1);
    }

    [Fact]
    public async Task SonarrClient_QueueRead_WhenBodyStalls_FailsAfterTimeout()
    {
        await using StallingServer server = new();
        using ServiceProvider provider = BuildProvider();
        IDynamicHttpClientFactory factory = provider.GetRequiredService<IDynamicHttpClientFactory>();
        RegisterRetryClient(factory, timeout: TimeoutSeconds);
        SonarrClient client = CreateSonarrClient(provider);

        ResponseBodyTimeoutException exception = await Should.ThrowAsync<ResponseBodyTimeoutException>(
            () => client.GetQueueItemsAsync(CreateInstance(server.BaseUri), 1).WaitAsync(ReadDeadline));

        exception.Message.ShouldBe($"no data received for {TimeoutSeconds} seconds");
        server.RequestCount.ShouldBe(1);
    }

    [Fact]
    public async Task SonarrClient_StreamAllSeries_WhenBodyStalls_FailsAfterTimeout()
    {
        await using StallingServer server = new();
        using ServiceProvider provider = BuildProvider();
        IDynamicHttpClientFactory factory = provider.GetRequiredService<IDynamicHttpClientFactory>();
        RegisterRetryClient(factory, timeout: TimeoutSeconds);
        SonarrClient client = CreateSonarrClient(provider);
        int yielded = 0;

        async Task ReadAllSeriesAsync()
        {
            await foreach (SearchableSeries series in client.StreamAllSeriesAsync(CreateInstance(server.BaseUri)))
            {
                yielded++;
            }
        }

        ResponseBodyTimeoutException exception =
            await Should.ThrowAsync<ResponseBodyTimeoutException>(() => ReadAllSeriesAsync().WaitAsync(ReadDeadline));

        exception.Message.ShouldBe($"no data received for {TimeoutSeconds} seconds");
        yielded.ShouldBe(1);
    }

    [Fact]
    public async Task PostWithRetry_WhenBodyStalls_SendsOneRequest()
    {
        await using StallingServer server = new();
        using ServiceProvider provider = BuildProvider();
        IDynamicHttpClientFactory factory = provider.GetRequiredService<IDynamicHttpClientFactory>();
        RegisterRetryClient(factory, timeout: TimeoutSeconds);

        using HttpClient client = CreateRetryClient(provider);
        using StringContent content = new("{}");
        Task<HttpResponseMessage> post = client.PostAsync(server.BaseUri, content);

        ResponseBodyTimeoutException exception = await Should.ThrowAsync<ResponseBodyTimeoutException>(
            () => post.WaitAsync(ReadDeadline));

        exception.Message.ShouldBe($"no data received for {TimeoutSeconds} seconds");
        exception.ShouldBeAssignableTo<HttpRequestException>();
        server.RequestCount.ShouldBe(1);
    }

    [Fact]
    public async Task FactoryClient_WhenHttpTimeoutSettingChanges_NewClientUsesTheNewTimeout()
    {
        await using StallingServer server = new();
        using ServiceProvider provider = BuildProvider();
        IDynamicHttpClientFactory factory = provider.GetRequiredService<IDynamicHttpClientFactory>();
        RegisterRetryClient(factory, timeout: TimeoutSeconds);

        using HttpClient firstClient = factory.CreateClient(Constants.HttpClientWithRetryName);
        firstClient.Timeout.ShouldBe(TimeSpan.FromSeconds(TimeoutSeconds));
        firstClient.Timeout = ReadDeadline;
        using (HttpResponseMessage firstResponse = await firstClient.GetAsync(server.BaseUri, HttpCompletionOption.ResponseHeadersRead).WaitAsync(ReadDeadline))
        {
            await using Stream firstStream = await firstResponse.Content.ReadAsStreamAsync().WaitAsync(ReadDeadline);
            await Should.ThrowAsync<ResponseBodyTimeoutException>(() => ReadUntilTimeoutAsync(firstStream).WaitAsync(ReadDeadline));
        }

        factory.UpdateAllClientsFromGeneralConfig(new GeneralConfig
        {
            HttpTimeout = 7,
            HttpMaxRetries = 1,
            HttpCertificateValidation = CertificateValidationType.Enabled,
            HttpSendUserAgent = false,
        });

        using HttpClient secondClient = factory.CreateClient(Constants.HttpClientWithRetryName);
        secondClient.Timeout.ShouldBe(TimeSpan.FromSeconds(7));
        secondClient.Timeout = ReadDeadline;
        using HttpResponseMessage secondResponse = await secondClient.GetAsync(server.BaseUri, HttpCompletionOption.ResponseHeadersRead).WaitAsync(ReadDeadline);
        await using Stream secondStream = await secondResponse.Content.ReadAsStreamAsync().WaitAsync(ReadDeadline);

        Stopwatch stopwatch = Stopwatch.StartNew();
        ResponseBodyTimeoutException exception =
            await Should.ThrowAsync<ResponseBodyTimeoutException>(() => ReadUntilTimeoutAsync(secondStream).WaitAsync(ReadDeadline));

        exception.Message.ShouldBe("no data received for 7 seconds");
        stopwatch.Elapsed.ShouldBeGreaterThanOrEqualTo(TimeSpan.FromSeconds(6.5));
    }

    [Fact]
    public async Task SonarrClient_WhenHttpTimeoutSettingChanges_UsesTheNewTimeoutForCachedHandlers()
    {
        await using StallingServer server = new();
        using ServiceProvider provider = BuildProvider();
        IDynamicHttpClientFactory factory = provider.GetRequiredService<IDynamicHttpClientFactory>();
        RegisterRetryClient(factory, timeout: 100);
        _ = CreateSonarrClient(provider);

        factory.UpdateAllClientsFromGeneralConfig(new GeneralConfig
        {
            HttpTimeout = TimeoutSeconds,
            HttpMaxRetries = 1,
            HttpCertificateValidation = CertificateValidationType.Enabled,
            HttpSendUserAgent = false,
        });

        SonarrClient client = CreateSonarrClient(provider);
        ResponseBodyTimeoutException exception = await Should.ThrowAsync<ResponseBodyTimeoutException>(
            () => client.GetQueueItemsAsync(CreateInstance(server.BaseUri), 1).WaitAsync(ReadDeadline));

        exception.Message.ShouldBe($"no data received for {TimeoutSeconds} seconds");
    }
}
