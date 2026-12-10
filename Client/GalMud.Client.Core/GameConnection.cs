using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace GalMud.Client.Core;

/// <summary>
/// A WebSocket link to the game server. Commands are sent one at a time and each gets one reply, in order.
/// The server may also push feed messages at any time (ADR 005). A background reader tells them apart: a
/// reply always carries <c>cmd</c>, a push never does. Pushes are raised through <see cref="Pushed"/>.
/// </summary>
public sealed class GameConnection : IAsyncDisposable
{
    public static readonly Uri DefaultUri = new("ws://127.0.0.1:5200/ws");

    /// <summary>Largest message accepted. Messages are small JSON documents; this bounds memory if a server misbehaves.</summary>
    public const int MaxReplyBytes = 4 * 1024 * 1024;

    private readonly WebSocket _socket;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Channel<string> _replies = Channel.CreateUnbounded<string>();
    private readonly Task _reader;

    /// <summary>Wraps an already-open socket (tests pass an in-memory one) and starts reading it.</summary>
    public GameConnection(WebSocket socket)
    {
        _socket = socket;
        _reader = Task.Run(ReadLoopAsync);
    }

    public static async Task<GameConnection> ConnectAsync(Uri uri, CancellationToken ct = default)
    {
        var socket = new ClientWebSocket();
        try
        {
            await socket.ConnectAsync(uri, ct);
            return new GameConnection(socket);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>A pushed feed message, as received. Raised on the reader's thread, in arrival order.</summary>
    public event Action<string>? Pushed;

    /// <summary>
    /// The connection ended (INC-013): the server closed it, or reading failed. Raised once, on the reader's thread,
    /// with a sentence saying why, e.g. "Server closed the connection: Server shutting down."
    /// </summary>
    public event Action<string>? Closed;

    public bool IsOpen => _socket.State == WebSocketState.Open && !_reader.IsCompleted;

    /// <summary>Sends one command and returns the server's reply text, unaltered.</summary>
    /// <exception cref="WebSocketException">The server closed the connection or sent something unreadable.</exception>
    public async Task<string> SendAsync(string command, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await _socket.SendAsync(Encoding.UTF8.GetBytes(command), WebSocketMessageType.Text, true, ct);
            try
            {
                return await _replies.Reader.ReadAsync(ct);
            }
            catch (ChannelClosedException ex)
            {
                throw ex.InnerException as WebSocketException
                      ?? new WebSocketException(WebSocketError.ConnectionClosedPrematurely, "The connection closed.");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        Exception? failure = null;
        var buffer = new byte[16 * 1024];
        try
        {
            while (true)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await _socket.ReceiveAsync(buffer, CancellationToken.None);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        // Answer the close, so the server need not wait for it (e.g. when it is shutting down).
                        if (_socket.State == WebSocketState.CloseReceived)
                        {
                            using var answer = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                            try { await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, answer.Token); }
                            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { /* already gone */ }
                        }
                        throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely,
                            string.IsNullOrEmpty(result.CloseStatusDescription)
                                ? $"Server closed the connection ({result.CloseStatus})."
                                : $"Server closed the connection: {result.CloseStatusDescription}");
                    }
                    if (result.MessageType != WebSocketMessageType.Text)
                        throw new WebSocketException(WebSocketError.InvalidMessageType, "Server sent a non-text message.");
                    if (message.Length + result.Count > MaxReplyBytes)
                        throw new WebSocketException(WebSocketError.Faulted, $"Message larger than {MaxReplyBytes} bytes.");
                    message.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                var text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                if (IsPush(text)) Pushed?.Invoke(text);
                else _replies.Writer.TryWrite(text);
            }
        }
        catch (Exception ex)
        {
            failure = ex as WebSocketException ?? new WebSocketException(WebSocketError.Faulted, ex.Message, ex);
        }
        finally
        {
            _replies.Writer.TryComplete(failure);
            Closed?.Invoke(failure?.Message ?? "The connection closed.");
        }
    }

    /// <summary>A JSON object without <c>cmd</c> is a push. Anything else is treated as a reply, so its error shows.</summary>
    private static bool IsPush(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.ValueKind == JsonValueKind.Object && !doc.RootElement.TryGetProperty("cmd", out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_socket.State == WebSocketState.Open)
        {
            // Only the reader receives, so close the output and let the reader see the server's close.
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", cts.Token); }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { /* already gone */ }
        }
        await Task.WhenAny(_reader, Task.Delay(TimeSpan.FromSeconds(5)));
        _socket.Abort();
        _socket.Dispose();
        await Task.WhenAny(_reader, Task.Delay(TimeSpan.FromSeconds(1)));
        _gate.Dispose();
    }
}
