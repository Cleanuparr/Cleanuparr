using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Cleanuparr.Infrastructure.Tests.TestHelpers;

public sealed class TestSmtpServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly bool _supportStartTls;
    private readonly bool _advertiseAuth;
    private readonly X509Certificate2? _certificate;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Task _acceptLoop;
    private volatile bool _sawAuth;

    public int Port { get; }

    public bool SawAuth => _sawAuth;

    public TestSmtpServer(bool supportStartTls, bool advertiseAuth, X509Certificate2? certificate = null)
    {
        _supportStartTls = supportStartTls;
        _advertiseAuth = advertiseAuth;
        _certificate = certificate;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public void Dispose()
    {
        _cancellation.Cancel();
        _listener.Stop();
        try
        {
            _acceptLoop.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        _cancellation.Dispose();
        _certificate?.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_cancellation.IsCancellationRequested)
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(_cancellation.Token);
                await HandleClientAsync(client);
            }
        }
        catch (Exception exception) when (
            exception is OperationCanceledException
                or ObjectDisposedException
                or SocketException)
        {
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using TcpClient _ = client;
        try
        {
            Stream stream = client.GetStream();
            StreamReader reader = CreateReader(stream);
            StreamWriter writer = CreateWriter(stream);

            await WriteAsync(writer, "220 localhost ESMTP");

            while (true)
            {
                string? line = await reader.ReadLineAsync(_cancellation.Token);
                if (line is null)
                {
                    return;
                }

                if (line.StartsWith("EHLO", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteAsync(writer, "250-localhost");
                    if (_supportStartTls)
                    {
                        await WriteAsync(writer, "250-STARTTLS");
                    }

                    if (_advertiseAuth)
                    {
                        await WriteAsync(writer, "250-AUTH PLAIN");
                    }

                    await WriteAsync(writer, "250 8BITMIME");
                }
                else if (line.StartsWith("HELO", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteAsync(writer, "250 localhost");
                }
                else if (line.StartsWith("STARTTLS", StringComparison.OrdinalIgnoreCase))
                {
                    if (!_supportStartTls || _certificate is null)
                    {
                        await WriteAsync(writer, "454 4.7.0 TLS not available");
                        continue;
                    }

                    await WriteAsync(writer, "220 2.0.0 Ready to start TLS");
                    SslStream sslStream = new(stream, leaveInnerStreamOpen: false);
                    await sslStream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate = _certificate,
                        ClientCertificateRequired = false,
                        EnabledSslProtocols = SslProtocols.None,
                        CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                    });
                    stream = sslStream;
                    reader = CreateReader(stream);
                    writer = CreateWriter(stream);
                }
                else if (line.StartsWith("AUTH", StringComparison.OrdinalIgnoreCase))
                {
                    _sawAuth = true;
                    string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 2)
                    {
                        await WriteAsync(writer, "334 ");
                        await reader.ReadLineAsync(_cancellation.Token);
                    }

                    await WriteAsync(writer, "235 2.7.0 Authentication successful");
                }
                else if (_advertiseAuth && !_sawAuth && line.StartsWith("MAIL FROM", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteAsync(writer, "530 5.7.0 Authentication required");
                }
                else if (line.StartsWith("MAIL FROM", StringComparison.OrdinalIgnoreCase)
                    || line.StartsWith("RCPT TO", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteAsync(writer, "250 2.1.0 OK");
                }
                else if (line.StartsWith("DATA", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteAsync(writer, "354 End data with <CR><LF>.<CR><LF>");
                    while (true)
                    {
                        string? dataLine = await reader.ReadLineAsync(_cancellation.Token);
                        if (dataLine is null || dataLine == ".")
                        {
                            break;
                        }
                    }

                    await WriteAsync(writer, "250 2.0.0 OK queued");
                }
                else if (line.StartsWith("QUIT", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteAsync(writer, "221 2.0.0 Bye");
                    return;
                }
                else
                {
                    await WriteAsync(writer, "250 2.0.0 OK");
                }
            }
        }
        catch (Exception exception) when (
            exception is IOException
                or SocketException
                or AuthenticationException
                or OperationCanceledException
                or ObjectDisposedException)
        {
        }
    }

    private static StreamReader CreateReader(Stream stream) => new(
        stream,
        Encoding.ASCII,
        detectEncodingFromByteOrderMarks: false,
        bufferSize: 1024,
        leaveOpen: true);

    private static StreamWriter CreateWriter(Stream stream) => new(
        stream,
        new UTF8Encoding(false),
        bufferSize: 1024,
        leaveOpen: true)
    {
        NewLine = "\r\n",
        AutoFlush = true,
    };

    private static Task WriteAsync(StreamWriter writer, string line) => writer.WriteLineAsync(line);
}
