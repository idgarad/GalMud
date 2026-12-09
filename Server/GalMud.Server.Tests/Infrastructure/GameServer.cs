using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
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

/// <summary>One player connection. Sends a text command and returns the parsed JSON reply.</summary>
public sealed class GameClient : IAsyncDisposable
{
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(10);
    private readonly WebSocket _socket;

    internal GameClient(WebSocket socket) => _socket = socket;

    /// <summary>Sends one command and waits (bounded) for exactly one reply.</summary>
    /// <exception cref="TimeoutException">No complete reply within the timeout.</exception>
    public async Task<JsonElement> SendAsync(string command)
    {
        using var cts = new CancellationTokenSource(ReplyTimeout);
        await _socket.SendAsync(Encoding.UTF8.GetBytes(command), WebSocketMessageType.Text, true, cts.Token);

        var buffer = new byte[64 * 1024];
        var total = 0;
        WebSocketReceiveResult result;
        do
        {
            result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer, total, buffer.Length - total), cts.Token);
            total += result.Count;
        } while (!result.EndOfMessage);

        using var doc = JsonDocument.Parse(buffer.AsMemory(0, total));
        return doc.RootElement.Clone();
    }

    /// <summary>Closes the session cleanly, as a disconnecting player would.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_socket.State == WebSocketState.Open)
        {
            using var cts = new CancellationTokenSource(ReplyTimeout);
            await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", cts.Token);
        }
        _socket.Dispose();
    }
}
