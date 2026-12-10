using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GalMud.Server.Tests.Infrastructure;

/// <summary>
/// Hosts the real server in memory (ASP.NET Core TestServer) against the test database.
/// The WebSocket traffic and SQL are real; only the network socket is replaced by the in-memory host.
/// </summary>
public sealed class GameServer : WebApplicationFactory<Program>
{
    private readonly string _connectionString;
    private readonly string? _environment;
    private readonly IReadOnlyDictionary<string, string?> _settings;
    private readonly Action<IServiceCollection>? _services;

    /// <param name="connectionString">PostgreSQL connection string the server should use.</param>
    /// <param name="environment">Hosting environment; the test host's default is Development.</param>
    /// <param name="settings">Configuration overrides, applied after the appsettings files.</param>
    /// <param name="services">Test-only service registrations, applied after the server's own.</param>
    public GameServer(string connectionString, string? environment = null, IReadOnlyDictionary<string, string?>? settings = null,
        Action<IServiceCollection>? services = null)
    {
        _services = services;
        _connectionString = connectionString;
        _environment = environment;
        _settings = settings ?? new Dictionary<string, string?>();
    }

    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:GalMud", _connectionString);
        if (_environment is not null) builder.UseEnvironment(_environment);
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(_settings));
        if (_services is not null) builder.ConfigureTestServices(_services);
    }

    /// <summary>Starts the server now (it otherwise starts on first use), so startup errors surface here.</summary>
    public void Start() => _ = Server;

    /// <summary>Opens a new WebSocket session to the server's game endpoint.</summary>
    public async Task<GameClient> ConnectAsync() => new GameClient(await ConnectSocketAsync());

    /// <summary>Opens a bare WebSocket to the game endpoint, for driving the client core.</summary>
    public async Task<WebSocket> ConnectSocketAsync()
    {
        var client = Server.CreateWebSocketClient();
        return await client.ConnectAsync(new Uri(Server.BaseAddress, "ws"), CancellationToken.None);
    }
}

/// <summary>
/// One player connection. Sends a text command and returns the parsed JSON reply. A background reader
/// separates replies (they always carry <c>cmd</c>) from pushed feed messages (they never do, ADR 005),
/// which are queued for <see cref="NextFeedAsync"/>.
/// </summary>
public sealed class GameClient : IAsyncDisposable
{
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(10);
    private readonly WebSocket _socket;
    private readonly Channel<JsonElement> _replies = Channel.CreateUnbounded<JsonElement>();
    private readonly Channel<JsonElement> _feeds = Channel.CreateUnbounded<JsonElement>();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Task _reader;

    internal GameClient(WebSocket socket)
    {
        _socket = socket;
        _reader = Task.Run(ReadLoopAsync);
    }

    private async Task ReadLoopAsync()
    {
        var buffer = new byte[1024 * 1024];
        try
        {
            while (true)
            {
                var total = 0;
                WebSocketReceiveResult result;
                do
                {
                    result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer, total, buffer.Length - total), CancellationToken.None);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        // Record why, and answer the close, as a well-behaved client does.
                        CloseStatus = result.CloseStatus;
                        CloseDescription = result.CloseStatusDescription;
                        if (_socket.State == WebSocketState.CloseReceived)
                            await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
                        return;
                    }
                    total += result.Count;
                } while (!result.EndOfMessage);

                using var doc = JsonDocument.Parse(buffer.AsMemory(0, total));
                var message = doc.RootElement.Clone();
                var target = message.TryGetProperty("cmd", out _) ? _replies : _feeds;
                target.Writer.TryWrite(message);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or OperationCanceledException)
        {
        }
        finally
        {
            _replies.Writer.TryComplete();
            _feeds.Writer.TryComplete();
        }
    }

    /// <summary>The status the server closed with, once it has.</summary>
    public WebSocketCloseStatus? CloseStatus { get; private set; }
    public string? CloseDescription { get; private set; }

    /// <summary>Completes when the connection has closed.</summary>
    public Task Closed => _reader;

    /// <summary>Sends one command and waits (bounded) for its reply. Feed messages in between are queued.</summary>
    /// <exception cref="TimeoutException">No reply within the timeout.</exception>
    public async Task<JsonElement> SendAsync(string command)
    {
        await _gate.WaitAsync();
        try
        {
            using var cts = new CancellationTokenSource(ReplyTimeout);
            await _socket.SendAsync(Encoding.UTF8.GetBytes(command), WebSocketMessageType.Text, true, cts.Token);
            try
            {
                return await _replies.Reader.ReadAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException($"No reply to '{command}' within {ReplyTimeout.TotalSeconds} s.");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The next pushed feed message, or null if none arrives within <paramref name="timeout"/>.</summary>
    public async Task<JsonElement?> NextFeedAsync(TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            return await _feeds.Reader.ReadAsync(cts.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ChannelClosedException)
        {
            return null;
        }
    }

    /// <summary>Discards queued feed messages and returns how many there were.</summary>
    public int DrainFeeds()
    {
        var n = 0;
        while (_feeds.Reader.TryRead(out _)) n++;
        return n;
    }

    /// <summary>Closes the session cleanly, as a disconnecting player would.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_socket.State == WebSocketState.Open)
        {
            using var cts = new CancellationTokenSource(ReplyTimeout);
            try { await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", cts.Token); }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
        }
        await Task.WhenAny(_reader, Task.Delay(ReplyTimeout));
        _socket.Dispose();
    }
}
