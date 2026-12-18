using System.Net.WebSockets;
using System.Text;

namespace Grail.Core.Voice;

/// <summary>
/// WebSocket transport for Gemini Live API using the x-goog-api-key header so the API key never appears in the URI.
/// </summary>
public sealed class ClientWebSocketLiveTransport : IGeminiLiveTransport
{
    private const int MaxMessageBytes = 4 * 1024 * 1024;
    private readonly ClientWebSocket _socket = new();
    private bool _disposed;

    public async Task ConnectAsync(Uri endpoint, string apiKey, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(endpoint);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new ArgumentException("Chiave API obbligatoria per Gemini Live.", nameof(apiKey));
        }

        _socket.Options.SetRequestHeader("x-goog-api-key", apiKey.Trim());
        await _socket.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
    }

    public async Task SendTextAsync(string json, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        await _socket.SendAsync(
            new ArraySegment<byte>(bytes),
            WebSocketMessageType.Text,
            endOfMessage: true,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<string?> ReceiveTextAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        byte[] buffer = new byte[16 * 1024];
        using var stream = new MemoryStream();

        while (true)
        {
            WebSocketReceiveResult result = await _socket
                .ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken)
                .ConfigureAwait(false);

            if (result.MessageType == WebSocketMessageType.Close)
            {
                string detail = _socket.CloseStatusDescription ?? string.Empty;
                if (_socket.CloseStatus is WebSocketCloseStatus.NormalClosure or null && string.IsNullOrWhiteSpace(detail))
                {
                    return null;
                }

                throw new InvalidOperationException(
                    $"Connessione Gemini Live chiusa dal server ({_socket.CloseStatus}): {detail}".Trim());
            }

            if (result.Count > 0)
            {
                if (stream.Length + result.Count > MaxMessageBytes)
                {
                    throw new InvalidOperationException("Messaggio Gemini Live troppo grande.");
                }

                stream.Write(buffer, 0, result.Count);
            }

            if (result.EndOfMessage)
            {
                // Gemini Live API can send JSON payloads in either Text or Binary UTF-8 frames.
                return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
            }
        }
    }

    public async Task CloseAsync(CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return;
        }

        if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try
            {
                await _socket
                    .CloseAsync(WebSocketCloseStatus.NormalClosure, "SessionClosed", cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (WebSocketException)
            {
                // Ignore transport teardown errors during close.
            }
            catch (OperationCanceledException)
            {
                _socket.Abort();
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            _socket.Dispose();
        }

        return ValueTask.CompletedTask;
    }
}

