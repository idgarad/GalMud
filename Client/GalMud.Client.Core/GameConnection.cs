using System.Net.WebSockets;
using System.Text;

namespace GalMud.Client.Core;

/// <summary>
/// A WebSocket link to the game server. The protocol (Server/README.md) is one text command in,
/// one JSON text reply out, so commands are sent strictly one at a time.
/// </summary>
public sealed class GameConnection : IAsyncDisposable
{
    public static readonly Uri DefaultUri = new("ws://127.0.0.1:5200/ws");

    /// <summary>Largest reply accepted. Replies are small JSON documents; this bounds memory if a server misbehaves.</summary>
    public const int MaxReplyBytes = 4 * 1024 * 1024;

    private readonly WebSocket _socket;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Wraps an already-open socket (tests pass an in-memory one).</summary>
    public GameConnection(WebSocket socket) => _socket = socket;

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

    public bool IsOpen => _socket.State == WebSocketState.Open;

    /// <summary>Sends one command and returns the server's reply text, unaltered.</summary>
    /// <exception cref="WebSocketException">The server closed the connection or sent something other than text.</exception>
    public async Task<string> SendAsync(string command, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await _socket.SendAsync(Encoding.UTF8.GetBytes(command), WebSocketMessageType.Text, true, ct);

            using var reply = new MemoryStream();
            var buffer = new byte[16 * 1024];
            WebSocketReceiveResult result;
            do
            {
                result = await _socket.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close)
                    throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely,
                        $"Server closed the connection ({result.CloseStatus}: {result.CloseStatusDescription}).");
                if (result.MessageType != WebSocketMessageType.Text)
                    throw new WebSocketException(WebSocketError.InvalidMessageType, "Server sent a non-text message.");
                if (reply.Length + result.Count > MaxReplyBytes)
                    throw new WebSocketException(WebSocketError.Faulted, $"Reply larger than {MaxReplyBytes} bytes.");
                reply.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            return Encoding.UTF8.GetString(reply.GetBuffer(), 0, (int)reply.Length);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_socket.State == WebSocketState.Open)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", cts.Token); }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { /* already gone */ }
        }
        _socket.Dispose();
        _gate.Dispose();
    }
}
