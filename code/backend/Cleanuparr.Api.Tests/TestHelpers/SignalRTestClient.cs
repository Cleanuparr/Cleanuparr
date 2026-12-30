using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;

namespace Cleanuparr.Api.Tests.TestHelpers;

public sealed class SignalRTestClient : IAsyncDisposable
{
    private readonly WebSocket _socket;
    private readonly StringBuilder _buffer = new();

    private SignalRTestClient(WebSocket socket)
    {
        _socket = socket;
    }

    public static async Task<SignalRTestClient> ConnectAsync(
        WebSocketClient client,
        Uri uri,
        CancellationToken cancellationToken = default)
    {
        WebSocket socket = await client.ConnectAsync(uri, cancellationToken);
        SignalRTestClient signalrClient = new(socket);

        await signalrClient.SendMessageAsync("{\"protocol\":\"json\",\"version\":1}", cancellationToken);

        try
        {
            string? handshake = await signalrClient.ReadMessageAsync(TimeSpan.FromSeconds(5), cancellationToken);
            if (handshake is null)
            {
                throw new InvalidOperationException("The SignalR handshake connection closed.");
            }
        }
        catch
        {
            await signalrClient.DisposeAsync();
            throw;
        }

        return signalrClient;
    }

    public Task SendMessageAsync(string json, CancellationToken cancellationToken = default)
    {
        byte[] payload = Encoding.UTF8.GetBytes(json + "\u001e");
        return _socket.SendAsync(payload, WebSocketMessageType.Text, true, cancellationToken);
    }

    public async Task<string?> ReadMessageAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        string? bufferedMessage = TakeBufferedMessage();
        if (bufferedMessage is not null)
        {
            return bufferedMessage;
        }

        using CancellationTokenSource timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        byte[] chunk = new byte[4096];

        while (true)
        {
            WebSocketReceiveResult result;
            try
            {
                result = await _socket.ReceiveAsync(chunk, timeoutSource.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("Timed out waiting for a SignalR message.");
            }

            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            _buffer.Append(Encoding.UTF8.GetString(chunk, 0, result.Count));
            string? message = TakeBufferedMessage();
            if (message is not null)
            {
                return message;
            }
        }
    }

    public async Task<string> WaitForMessageAsync(
        Func<string, bool> predicate,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        DateTime deadline = DateTime.UtcNow + timeout;

        while (true)
        {
            TimeSpan remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                throw new TimeoutException("Timed out waiting for a matching SignalR message.");
            }

            string? message;
            try
            {
                message = await ReadMessageAsync(remaining, cancellationToken);
            }
            catch (TimeoutException)
            {
                throw new TimeoutException("Timed out waiting for a matching SignalR message.");
            }

            if (message is null)
            {
                throw new InvalidOperationException("The SignalR connection closed before the expected message arrived.");
            }

            if (predicate(message))
            {
                return message;
            }

            if (IsCloseMessage(message))
            {
                throw new InvalidOperationException("The server closed the SignalR connection.");
            }
        }
    }

    public async Task<bool> WaitForCloseAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        DateTime deadline = DateTime.UtcNow + timeout;

        while (true)
        {
            TimeSpan remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                return false;
            }

            string? message;
            try
            {
                message = await ReadMessageAsync(remaining, cancellationToken);
            }
            catch (TimeoutException)
            {
                return false;
            }

            if (message is null || IsCloseMessage(message))
            {
                return true;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try
            {
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
            }
            catch (Exception)
            {
            }
        }

        _socket.Dispose();
    }

    private string? TakeBufferedMessage()
    {
        string text = _buffer.ToString();
        int separator = text.IndexOf('\u001e');
        if (separator < 0)
        {
            return null;
        }

        _buffer.Remove(0, separator + 1);
        return text[..separator];
    }

    private static bool IsCloseMessage(string message)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(message);
            return document.RootElement.TryGetProperty("type", out JsonElement type) &&
                   type.GetInt32() == 7;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
