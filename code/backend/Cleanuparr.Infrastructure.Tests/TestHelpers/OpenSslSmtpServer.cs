using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

namespace Cleanuparr.Infrastructure.Tests.TestHelpers;

public sealed class OpenSslSmtpServer : IDisposable
{
    private readonly string _tempDir;
    private readonly TcpListener _listener;
    private readonly Process _process;
    private readonly int _tlsPort;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Task _acceptLoop;

    public int Port { get; }

    public OpenSslSmtpServer()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "cleanuparr-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        string certificatePath = Path.Combine(_tempDir, "cert.pem");
        string keyPath = Path.Combine(_tempDir, "key.pem");

        RunOpenSsl(
            "req",
            "-x509",
            "-newkey",
            "rsa:2048",
            "-keyout",
            keyPath,
            "-out",
            certificatePath,
            "-days",
            "1",
            "-nodes",
            "-subj",
            "/CN=cleanuparr-test");

        _tlsPort = GetFreePort();
        _process = StartOpenSslServer(certificatePath, keyPath, _tlsPort);
        _process.StandardInput.NewLine = "\r\n";

        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public void Dispose()
    {
        _cancellation.Cancel();
        _listener.Stop();
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
        }

        _process.WaitForExit(2000);
        _process.Dispose();
        _cancellation.Dispose();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private static void RunOpenSsl(params string[] arguments)
    {
        ProcessStartInfo info = new("openssl")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(info)
            ?? throw new InvalidOperationException("openssl did not start");
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"openssl failed: {error}");
        }
    }

    private static Process StartOpenSslServer(string certificatePath, string keyPath, int port)
    {
        ProcessStartInfo info = new("openssl")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in new[]
        {
            "s_server",
            "-accept",
            $"127.0.0.1:{port}",
            "-cert",
            certificatePath,
            "-key",
            keyPath,
            "-quiet",
            "-naccept",
            "1",
        })
        {
            info.ArgumentList.Add(argument);
        }

        return Process.Start(info)
            ?? throw new InvalidOperationException("openssl s_server did not start");
    }

    private static int GetFreePort()
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            TcpClient client = await _listener.AcceptTcpClientAsync(_cancellation.Token);
            await HandleClientAsync(client);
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
            StreamReader reader = new(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
            StreamWriter writer = new(stream, new UTF8Encoding(false), 1024, leaveOpen: true)
            {
                NewLine = "\r\n",
                AutoFlush = true,
            };
            await writer.WriteLineAsync("220 localhost ESMTP");

            while (true)
            {
                string? line = await reader.ReadLineAsync(_cancellation.Token);
                if (line is null)
                {
                    return;
                }

                if (line.StartsWith("EHLO", StringComparison.OrdinalIgnoreCase))
                {
                    await writer.WriteLineAsync("250-localhost");
                    await writer.WriteLineAsync("250-STARTTLS");
                    await writer.WriteLineAsync("250 8BITMIME");
                }
                else if (line.StartsWith("HELO", StringComparison.OrdinalIgnoreCase))
                {
                    await writer.WriteLineAsync("250 localhost");
                }
                else if (line.StartsWith("STARTTLS", StringComparison.OrdinalIgnoreCase))
                {
                    await writer.WriteLineAsync("220 2.0.0 Ready to start TLS");
                    await writer.FlushAsync();
                    await PumpTlsAsync(stream);
                    return;
                }
                else
                {
                    await writer.WriteLineAsync("250 2.0.0 OK");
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

    private async Task PumpTlsAsync(Stream clientStream)
    {
        using TcpClient sslClient = await ConnectToOpenSslAsync();
        NetworkStream sslStream = sslClient.GetStream();
        Task clientToOpenSsl = clientStream.CopyToAsync(sslStream, _cancellation.Token);
        Task openSslToClient = sslStream.CopyToAsync(clientStream, _cancellation.Token);

        await HandleTlsCommandsAsync();

        _cancellation.Cancel();
        try
        {
            await Task.WhenAll(clientToOpenSsl, openSslToClient);
        }
        catch (Exception exception) when (
            exception is OperationCanceledException
                or IOException
                or ObjectDisposedException)
        {
        }
    }

    private async Task<TcpClient> ConnectToOpenSslAsync()
    {
        for (int attempt = 0; attempt < 50; attempt++)
        {
            TcpClient client = new();
            try
            {
                await client.ConnectAsync(IPAddress.Loopback, _tlsPort, _cancellation.Token);
                return client;
            }
            catch (SocketException)
            {
                client.Dispose();
                await Task.Delay(50, _cancellation.Token);
            }
        }

        throw new InvalidOperationException("openssl s_server did not accept the TLS connection");
    }

    private async Task HandleTlsCommandsAsync()
    {
        StreamReader reader = _process.StandardOutput;
        while (!_cancellation.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(_cancellation.Token);
            if (line is null)
            {
                return;
            }

            if (line.StartsWith("EHLO", StringComparison.OrdinalIgnoreCase))
            {
                await SendToOpenSslAsync("250-localhost");
                await SendToOpenSslAsync("250 8BITMIME");
            }
            else if (line.StartsWith("HELO", StringComparison.OrdinalIgnoreCase))
            {
                await SendToOpenSslAsync("250 localhost");
            }
            else if (line.StartsWith("MAIL FROM", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("RCPT TO", StringComparison.OrdinalIgnoreCase))
            {
                await SendToOpenSslAsync("250 2.1.0 OK");
            }
            else if (line.StartsWith("DATA", StringComparison.OrdinalIgnoreCase))
            {
                await SendToOpenSslAsync("354 End data with <CR><LF>.<CR><LF>");
                while (true)
                {
                    string? dataLine = await reader.ReadLineAsync(_cancellation.Token);
                    if (dataLine is null || dataLine == ".")
                    {
                        break;
                    }
                }

                await SendToOpenSslAsync("250 2.0.0 OK queued");
            }
            else if (line.StartsWith("QUIT", StringComparison.OrdinalIgnoreCase))
            {
                await SendToOpenSslAsync("221 2.0.0 Bye");
                return;
            }
            else
            {
                await SendToOpenSslAsync("250 2.0.0 OK");
            }
        }
    }

    private async Task SendToOpenSslAsync(string line)
    {
        await _process.StandardInput.WriteLineAsync(line);
        await _process.StandardInput.FlushAsync();
    }
}
