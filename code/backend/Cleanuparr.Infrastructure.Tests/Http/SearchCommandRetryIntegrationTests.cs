using System.Net;
using System.Net.Sockets;
using System.Text;
using Cleanuparr.Domain.Entities.Arr;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Arr;
using Cleanuparr.Infrastructure.Features.ItemStriker;
using Cleanuparr.Infrastructure.Http.DynamicHttpClientSystem;
using Cleanuparr.Infrastructure.Services;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Cleanuparr.Shared.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Http;

/// <summary>
/// Drives the real Radarr client and retry pipeline against a server answering 503 and later 201.
/// </summary>
public sealed class SearchCommandRetryIntegrationTests
{
    private sealed class CommandServer : IAsyncDisposable
    {
        private const int UnavailableReplies = 2;
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;
        private int _commandRequestCount;

        public CommandServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = AcceptLoopAsync();
        }

        public int Port { get; }

        public int CommandRequestCount => Volatile.Read(ref _commandRequestCount);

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
                    (string method, string path) = await ReadRequestAsync(stream, _cts.Token);
                    (int status, string reason, string body) = Route(method, path);
                    byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
                    string headers =
                        $"HTTP/1.1 {status} {reason}\r\n" +
                        "Content-Type: application/json\r\n" +
                        $"Content-Length: {bodyBytes.Length}\r\n" +
                        "Connection: close\r\n\r\n";

                    await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), _cts.Token);
                    await stream.WriteAsync(bodyBytes, _cts.Token);
                    await stream.FlushAsync(_cts.Token);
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

        private (int Status, string Reason, string Body) Route(string method, string path)
        {
            if (method == "GET" && path.StartsWith("/api/v3/movie/", StringComparison.Ordinal))
            {
                return (200, "OK", "{\"id\":7,\"title\":\"Test Movie\"}");
            }

            if (method == "POST" && path == "/api/v3/command")
            {
                int attempt = Interlocked.Increment(ref _commandRequestCount);
                if (attempt <= UnavailableReplies)
                {
                    return (503, "Service Unavailable", "{\"message\":\"unavailable\"}");
                }

                return (201, "Created", "{\"id\":42}");
            }

            return (404, "Not Found", "{}");
        }

        private static async Task<(string Method, string Path)> ReadRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
        {
            List<byte> received = [];
            int headerEnd = -1;
            byte[] buffer = new byte[1024];
            int contentLength = 0;

            while (headerEnd < 0)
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

                headerEnd = FindHeaderEnd(received);
            }

            string headers = Encoding.ASCII.GetString(received.ToArray(), 0, headerEnd);
            string[] lines = headers.Split("\r\n");
            string[] requestLine = lines[0].Split(' ');

            foreach (string line in lines.Skip(1))
            {
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                {
                    contentLength = int.Parse(line.Split(':', 2)[1].Trim());
                }
            }

            int bodyBytesRead = received.Count - (headerEnd + 4);
            while (bodyBytesRead < contentLength)
            {
                int read = await stream.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                {
                    throw new IOException("connection closed before body");
                }

                bodyBytesRead += read;
            }

            return (requestLine[0], requestLine[1]);
        }

        private static int FindHeaderEnd(List<byte> received)
        {
            for (int index = 3; index < received.Count; index++)
            {
                if (received[index - 3] == '\r'
                    && received[index - 2] == '\n'
                    && received[index - 1] == '\r'
                    && received[index] == '\n')
                {
                    return index - 3;
                }
            }

            return -1;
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

    private static ArrInstance CreateInstance(Uri baseUri) => new()
    {
        Name = "unavailable-radarr",
        Url = baseUri,
        ApiKey = "test-key",
        Version = 5,
        Enabled = true,
    };

    [Fact]
    public async Task SearchItemAsync_WhenServerAnswers503Then201_ThrowsUnavailableThenReturnsCommandId()
    {
        await using CommandServer server = new();
        using ServiceProvider provider = BuildProvider();
        IDynamicHttpClientFactory factory = provider.GetRequiredService<IDynamicHttpClientFactory>();
        factory.RegisterRetryClient(
            Constants.HttpClientWithRetryName,
            timeout: 30,
            new RetryConfig { MaxRetries = 1, ExcludeUnauthorized = true },
            CertificateValidationType.Enabled,
            sendUserAgent: false);
        RadarrClient client = new(
            NullLogger<ArrClient>.Instance,
            provider.GetRequiredService<IHttpClientFactory>(),
            Substitute.For<IStriker>(),
            new PassThroughDryRunInterceptor());
        ArrInstance instance = CreateInstance(server.BaseUri);
        SearchItem item = new() { Id = 7 };

        HttpRequestException exception = await Should.ThrowAsync<HttpRequestException>(
            () => client.SearchItemAsync(instance, item));

        exception.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        server.CommandRequestCount.ShouldBe(2);

        long? commandId = await client.SearchItemAsync(instance, item);

        commandId.ShouldBe(42);
        server.CommandRequestCount.ShouldBe(3);
    }
}
