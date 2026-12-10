using System.IO.Pipelines;
using System.Net.WebSockets;
using System.Text;
using GalMud.Client.Core;

namespace GalMud.Client.Tests;

/// <summary>
/// An in-memory server for client tests: records each command it receives and answers with canned messages
/// (a reply, optionally preceded by pushes), and can push on its own. Both ends are real <see cref="WebSocket"/>
/// instances over in-memory pipes.
/// </summary>
public sealed class FakeServer : IAsyncDisposable
{
    private readonly WebSocket _server;
    private readonly Task _loop;
    private readonly Func<string, IReadOnlyList<string>> _messages;
    private readonly SemaphoreSlim _send = new(1, 1);

    public List<string> Received { get; } = new();
    public GameConnection Connection { get; }

    /// <param name="reply">Maps a received command to the reply text.</param>
    public FakeServer(Func<string, string> reply) : this(command => new[] { reply(command) }) { }

    /// <param name="messages">Maps a received command to the messages sent back, in order; the reply comes last.</param>
    public FakeServer(Func<string, IReadOnlyList<string>> messages)
    {
        _messages = messages;
        var toServer = new Pipe();
        var toClient = new Pipe();
        _server = WebSocket.CreateFromStream(new Duplex(toServer.Reader.AsStream(), toClient.Writer.AsStream()),
            isServer: true, subProtocol: null, keepAliveInterval: Timeout.InfiniteTimeSpan);
        var client = WebSocket.CreateFromStream(new Duplex(toClient.Reader.AsStream(), toServer.Writer.AsStream()),
            isServer: false, subProtocol: null, keepAliveInterval: Timeout.InfiniteTimeSpan);
        Connection = new GameConnection(client);
        _loop = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        var buffer = new byte[64 * 1024];
        while (_server.State is WebSocketState.Open or WebSocketState.CloseSent)
        {
            WebSocketReceiveResult r;
            try { r = await _server.ReceiveAsync(buffer, CancellationToken.None); }
            catch (Exception ex) when (ex is WebSocketException or IOException or ObjectDisposedException) { return; }
            if (r.MessageType == WebSocketMessageType.Close)
            {
                ClientClosed = true;
                // Complete the close handshake, as a real server does; a close answering ours needs nothing more.
                if (_server.State == WebSocketState.CloseReceived)
                    await _server.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
                return;
            }
            var command = Encoding.UTF8.GetString(buffer, 0, r.Count);
            lock (Received) Received.Add(command);
            foreach (var message in _messages(command)) await PushAsync(message);
        }
    }

    /// <summary>The client sent a close (its own, or an answer to <see cref="EvictAsync"/>).</summary>
    public bool ClientClosed { get; private set; }

    /// <summary>Closes the connection from the server's side, as a shutting-down server does, and waits (bounded) for the client's answer.</summary>
    public async Task EvictAsync(WebSocketCloseStatus status, string reason)
    {
        await _send.WaitAsync();
        try { await _server.CloseOutputAsync(status, reason, CancellationToken.None); }
        finally { _send.Release(); }
        await Task.WhenAny(_loop, Task.Delay(TimeSpan.FromSeconds(5)));
    }

    /// <summary>Sends one message to the client, unasked, as a feed push would be.</summary>
    public async Task PushAsync(string message)
    {
        await _send.WaitAsync();
        try { await _server.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, CancellationToken.None); }
        finally { _send.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        _server.Abort();
        _server.Dispose();
        await _loop;
    }

    /// <summary>Joins a read stream and a write stream into one duplex stream.</summary>
    private sealed class Duplex : Stream
    {
        private readonly Stream _read;
        private readonly Stream _write;
        public Duplex(Stream read, Stream write) { _read = read; _write = write; }
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => _read.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => _read.ReadAsync(buffer, ct);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => _read.ReadAsync(buffer, offset, count, ct);
        public override void Write(byte[] buffer, int offset, int count) => _write.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => _write.WriteAsync(buffer, ct);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => _write.WriteAsync(buffer, offset, count, ct);
        public override void Flush() => _write.Flush();
        public override Task FlushAsync(CancellationToken ct) => _write.FlushAsync(ct);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) { _read.Dispose(); _write.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
